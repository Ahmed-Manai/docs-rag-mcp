#:package ModelContextProtocol@2.4.0
#:package Microsoft.ML.Tokenizers@3.0.0
#:package Microsoft.ML.Tokenizers.Data.O200kBase@3.0.0

// Measures search quality on a set of questions with known answers. Indexes a folder once, then asks
// every question in each search mode and reports how often the expected page comes first (hit@1),
// how often it is in the top 3 (hit@3) and in the top 20 (recall@20), and the mean reciprocal rank
// over the top 10 (MRR). A reranker reorders the best 20 passages by default, so recall@20 shows
// whether the right page is there for it to find.
//
// It also counts the tokens an assistant reads to reach the right page: the passages up to and
// including the first right one, as search_docs returns them, counted with the GPT-4o tokenizer.
// This is the context a smaller topK could save when the right page ranks higher.
//
// With a few dozen questions, one question more or less is several points, so the evaluation also
// resamples the questions (bootstrap) and reports a 95% interval for each mode and for its
// difference from hybrid search. It lists the questions that no mode finds in the top 20: their
// answer usually uses other words than the question, which DOCSRAG_ALIASES can map.
//
// Questions listed under "unanswerable" have no answer in the documents. For them, the evaluation
// reports the score of the best passage, to show whether a score cutoff could tell them apart. It
// also reports the gap between the best passage and the best one from another page: when the
// documents answer a question, the right page might stand out more than any page does otherwise.
//
//   dotnet build
//   dotnet run samples/eval/eval.cs -- samples/eval/handbook.json .
//
//   git clone https://github.com/modelcontextprotocol/csharp-sdk /tmp/csharp-sdk
//   git -C /tmp/csharp-sdk checkout 64cfd66b147553d8cf953f9e2a374aae96014968
//   dotnet run samples/eval/eval.cs -- samples/eval/mcp-csharp-sdk-docs.json /tmp/csharp-sdk
//
//   mkdir /tmp/papers
//   curl -L -o /tmp/papers/attention.pdf https://arxiv.org/pdf/1706.03762v7
//   curl -L -o /tmp/papers/rag.pdf https://arxiv.org/pdf/2005.11401v4
//   curl -L -o /tmp/papers/bert.pdf https://arxiv.org/pdf/1810.04805v2
//   dotnet run samples/eval/eval.cs -- samples/eval/arxiv-papers.json /tmp/papers
//
// Uses Ollama by default; set the DOCSRAG_* variables to evaluate another embedding provider.
// When DOCSRAG_RERANK_ENDPOINT is set, hybrid search is also measured with reranking.
//
// --min sets how many questions hybrid search must get right, for example --min hit@3=13. Below
// that, the evaluation exits with code 2, so CI can catch a change that makes search worse.
// --min can be repeated, with hit@1, hit@3 or recall@20.
//
// A count can stay the same while the questions behind it change: one question drops and another
// takes its place. --baseline compares hybrid search with a file that lists which questions it got
// right, names every question that moved, and exits with code 2 when more than one question that
// was right is no longer right, even if as many others are now right instead. One is allowed, like
// the minimums, because Ollama's numbers differ slightly between machines. --write-baseline writes
// that file from this run, after a change that moves questions on purpose.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.Tokenizers;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

const int Depth = 20;
const int MrrDepth = 10;
const int Resamples = 10_000;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: dotnet run samples/eval/eval.cs -- <questions.json> <repository checkout> [--details] [--min hit@3=13] [--baseline file] [--write-baseline file]");
    return 1;
}

var minimums = new List<(string Metric, int Count)>();
string? baselineFile = null;
string? writeBaselineFile = null;
for (var i = 2; i < args.Length; i++)
{
    if (args[i] is "--baseline" or "--write-baseline")
    {
        if (i + 1 >= args.Length)
        {
            Console.Error.WriteLine($"{args[i]} takes a file, for example {args[i]} samples/eval/handbook.baseline.json.");
            return 1;
        }

        if (args[i] == "--baseline") baselineFile = Path.GetFullPath(args[++i]);
        else writeBaselineFile = Path.GetFullPath(args[++i]);
        continue;
    }

    if (args[i] != "--min")
    {
        continue;
    }

    var parts = i + 1 < args.Length ? args[++i].Split('=') : [];
    if (parts.Length != 2 || parts[0] is not ("hit@1" or "hit@3" or "recall@20")
        || !int.TryParse(parts[1], CultureInfo.InvariantCulture, out var count))
    {
        Console.Error.WriteLine("--min takes hit@1, hit@3 or recall@20 and a number of questions, for example --min hit@3=13.");
        return 1;
    }

    minimums.Add((parts[0], count));
}

var questionsFile = Path.GetFullPath(args[0]);
var checkout = Path.GetFullPath(args[1]);
var showDetails = args.Contains("--details");
string[] metrics = ["hit@1", "hit@3", "recall@20"];
Dictionary<string, string[]>? baseline = null;
if (baselineFile is not null)
{
    if (!File.Exists(baselineFile))
    {
        Console.Error.WriteLine($"The baseline {baselineFile} doesn't exist. Write it with --write-baseline.");
        return 1;
    }

    using var baselineJson = JsonDocument.Parse(File.ReadAllText(baselineFile));
    baseline = baselineJson.RootElement.GetProperty("hybrid").EnumerateObject()
        .ToDictionary(metric => metric.Name, metric => metric.Value.EnumerateArray().Select(q => q.GetString()!).ToArray());
}

using var json = JsonDocument.Parse(File.ReadAllText(questionsFile));
var folder = Path.Combine(checkout, json.RootElement.GetProperty("source").GetProperty("folder").GetString()!);
var questions = json.RootElement.GetProperty("questions").EnumerateArray()
    .Select(q => (Text: q.GetProperty("question").GetString()!,
                  Expected: q.GetProperty("expected").EnumerateArray().Select(e => e.GetString()!).ToArray()))
    .ToList();
var unanswerable = json.RootElement.TryGetProperty("unanswerable", out var list)
    ? list.EnumerateArray().Select(q => q.GetString()!).ToList()
    : [];

var project = Path.Combine(Directory.GetCurrentDirectory(), "src", "DocsRagMcp");
var database = Path.Combine(Path.GetTempPath(), $"docs-rag-eval-{Guid.NewGuid():N}.db");
var tokenizer = TiktokenTokenizer.CreateForModel("gpt-4o");
var hitLine = new Regex(@"^\[(\d+)\] (.+?)(?: > (.*))? \(score (-?[\d.]+)\)$", RegexOptions.Multiline);

try
{
    Console.WriteLine($"{questions.Count} questions and {unanswerable.Count} with no answer, documents in {folder}\n");
    Console.WriteLine("| Search mode | Right page first (hit@1) | Right page in top 3 (hit@3) | Right page in top 20 (recall@20) | MRR |");
    Console.WriteLine("|---|---|---|---|---|");

    var runs = new List<(string Name, string SearchMode, bool Rerank)> { ("vector", "vector", false), ("hybrid", "hybrid", false) };
    if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOCSRAG_RERANK_ENDPOINT")))
    {
        runs.Add(("hybrid + rerank", "hybrid", true));
    }

    var details = new List<string>();
    var ranksByMode = new List<(string Mode, int[] Ranks)>();
    var contextNeeded = new List<string>();
    var topScores = new List<string>();
    var topGaps = new List<string>();
    var warnings = new List<string>();
    var hybridCounts = new Dictionary<string, int>();
    foreach (var (mode, searchMode, rerank) in runs)
    {
        // When reranking fails or times out, the server logs a warning and keeps the normal order,
        // which would make reranking look worse than it is.
        var rerankFailures = 0;
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "docs-rag-mcp",
            Command = "dotnet",
            Arguments = ["run", "--no-build", "--project", project, "--", "--database", database, "--search-mode", searchMode],
            // An empty value turns reranking off for the runs without it.
            EnvironmentVariables = rerank ? null : new Dictionary<string, string?> { ["DOCSRAG_RERANK_ENDPOINT"] = string.Empty },
            StandardErrorLines = line =>
            {
                if (line.Contains("Reranking failed", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref rerankFailures);
                }
            },
        }));

        // The first run builds the index; the others find every file unchanged and reuse it.
        await CallAsync(client, "index_folder", new() { ["path"] = folder });

        int hit1 = 0, hit3 = 0, recall = 0;
        double reciprocalRanks = 0;
        var answeredScores = new List<double>();
        var answeredGaps = new List<double>();
        var ranksFound = new List<double>();
        var tokensToAnswer = new List<double>();
        var tokensForAll = new List<double>();
        var ranks = new int[questions.Count];
        var index = 0;
        foreach (var (text, expected) in questions)
        {
            var hits = await SearchAsync(client, text);
            // An expected answer is either a page ("guide.md") or a section of one ("guide.md > Setup").
            var rank = hits.FindIndex(hit => expected.Contains(hit.Page) || expected.Contains(hit.Full)) + 1;
            if (rank == 1) hit1++;
            if (rank is >= 1 and <= 3) hit3++;
            if (rank >= 1) recall++;
            ranks[index++] = rank;
            if (rank is >= 1 and <= MrrDepth) reciprocalRanks += 1.0 / rank;
            answeredScores.Add(hits.FirstOrDefault().Score);
            answeredGaps.Add(Gap(hits));
            tokensForAll.Add(hits.Sum(hit => hit.Tokens));
            if (rank >= 1)
            {
                ranksFound.Add(rank);
                tokensToAnswer.Add(hits.Take(rank).Sum(hit => hit.Tokens));
            }

            details.Add(string.Create(CultureInfo.InvariantCulture,
                $"{mode,-15} rank {(rank == 0 ? "-" : rank.ToString(CultureInfo.InvariantCulture)),2}  {text}  (top: {hits.FirstOrDefault().Full})"));
        }

        ranksByMode.Add((mode, ranks));
        if (mode == "hybrid")
        {
            hybridCounts["hit@1"] = hit1;
            hybridCounts["hit@3"] = hit3;
            hybridCounts["recall@20"] = recall;
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {mode} | {hit1} of {questions.Count} | {hit3} of {questions.Count} | {recall} of {questions.Count} | {reciprocalRanks / questions.Count:0.00} |"));

        if (ranksFound.Count > 0)
        {
            contextNeeded.Add(string.Create(CultureInfo.InvariantCulture,
                $"| {mode} | {Median(ranksFound):0.#} / {ranksFound.Max():0} | {Median(tokensToAnswer):0} / {tokensToAnswer.Average():0} | {Median(tokensForAll):0} |"));
        }

        if (unanswerable.Count > 0)
        {
            var noAnswerScores = new List<double>();
            var noAnswerGaps = new List<double>();
            foreach (var text in unanswerable)
            {
                var found = await SearchAsync(client, text);
                var top = found.FirstOrDefault();
                noAnswerScores.Add(top.Score);
                noAnswerGaps.Add(Gap(found));
                details.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{mode,-15} no answer, top score {top.Score:0.00}  {text}  (top: {top.Full})"));
            }

            // The highest cutoff that still keeps a result for every answerable question.
            var cutoff = answeredScores.Min();
            var rejected = noAnswerScores.Count(score => score < cutoff);
            topScores.Add(string.Create(CultureInfo.InvariantCulture,
                $"| {mode} | {answeredScores.Min():0.00} / {Median(answeredScores):0.00} | {Median(noAnswerScores):0.00} / {noAnswerScores.Max():0.00} | {rejected} of {unanswerable.Count} |"));
            topGaps.Add(string.Create(CultureInfo.InvariantCulture,
                $"| {mode} | {answeredGaps.Min():0.00} / {Median(answeredGaps):0.00} | {Median(noAnswerGaps):0.00} / {noAnswerGaps.Max():0.00} | {noAnswerGaps.Count(gap => gap < answeredGaps.Min())} of {unanswerable.Count} |"));
        }

        // Disposing the client stops the server, so every warning it logged has been read.
        await client.DisposeAsync();
        if (rerankFailures > 0)
        {
            var searches = questions.Count + unanswerable.Count;
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"Warning: reranking failed for {rerankFailures} of {searches} searches in the '{mode}' run, which kept the hybrid order. The reranker must answer within DOCSRAG_RERANK_TIMEOUT (30 seconds by default); see the server log."));
        }
    }

    warnings.ForEach(warning => Console.WriteLine($"\n{warning}"));

    Console.WriteLine();
    Console.WriteLine($"Context needed, over the questions whose right page is in the top {Depth} (tokens counted with the GPT-4o tokenizer):\n");
    Console.WriteLine($"| Search mode | Passages up to the right page (median / most) | Tokens up to the right page (median / mean) | Tokens for all {Depth} passages (median) |");
    Console.WriteLine("|---|---|---|---|");
    contextNeeded.ForEach(Console.WriteLine);

    // The same questions are resampled with replacement for every mode, so the difference between
    // two modes is compared question by question.
    var random = new Random(42);
    var samples = Enumerable.Range(0, Resamples)
        .Select(_ => Enumerable.Range(0, questions.Count).Select(_ => random.Next(questions.Count)).ToArray())
        .ToList();
    var hybridRanks = ranksByMode.Find(run => run.Mode == "hybrid").Ranks;
    Console.WriteLine();
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"95% intervals from {Resamples} resamples of the questions (bootstrap):\n"));
    Console.WriteLine("| Search mode | Right page first | MRR | Right page first, compared with hybrid |");
    Console.WriteLine("|---|---|---|---|");
    foreach (var (mode, ranks) in ranksByMode)
    {
        var firsts = samples.Select(sample => (double)sample.Count(i => ranks[i] == 1)).ToList();
        var mrrs = samples.Select(sample => sample.Average(i => ranks[i] is >= 1 and <= MrrDepth ? 1.0 / ranks[i] : 0)).ToList();
        var compared = hybridRanks is null || mode == "hybrid"
            ? "-"
            : Interval(samples.Select(sample => (double)(sample.Count(i => ranks[i] == 1) - sample.Count(i => hybridRanks[i] == 1))).ToList(), "+0;-0;0");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {mode} | {Interval(firsts, "0")} of {questions.Count} | {Interval(mrrs, "0.00")} | {compared} |"));
    }

    var neverFound = questions.Where((_, i) => ranksByMode.TrueForAll(run => run.Ranks[i] == 0)).ToList();
    if (neverFound.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Not in the top {Depth} in any search mode. The documents probably use other words for what these ask, which DOCSRAG_ALIASES can map:\n"));
        neverFound.ForEach(question => Console.WriteLine($"- {question.Text}"));
    }

    if (topScores.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine("| Search mode | Best passage score, answerable (lowest / median) | Best passage score, no answer (median / highest) | No-answer questions below every answerable one |");
        Console.WriteLine("|---|---|---|---|");
        topScores.ForEach(Console.WriteLine);
        Console.WriteLine();
        Console.WriteLine("| Search mode | Gap to the best other page, answerable (lowest / median) | Gap to the best other page, no answer (median / highest) | No-answer questions below every answerable one |");
        Console.WriteLine("|---|---|---|---|");
        topGaps.ForEach(Console.WriteLine);
    }

    if (showDetails)
    {
        Console.WriteLine();
        details.ForEach(Console.WriteLine);
    }

    // Which questions hybrid search gets right, by metric, to compare runs question by question.
    var rightNow = metrics.ToDictionary(metric => metric, metric => questions
        .Where((_, i) => metric switch
        {
            "hit@1" => hybridRanks![i] == 1,
            "hit@3" => hybridRanks![i] is >= 1 and <= 3,
            _ => hybridRanks![i] >= 1,
        })
        .Select(question => question.Text)
        .ToArray());

    if (writeBaselineFile is not null)
    {
        using (var stream = File.Create(writeBaselineFile))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteString("description",
                $"The questions of {Path.GetFileName(questionsFile)} that hybrid search got right when this file was written, for eval.cs --baseline.");
            writer.WriteStartObject("hybrid");
            foreach (var metric in metrics)
            {
                writer.WriteStartArray(metric);
                foreach (var question in rightNow[metric])
                {
                    writer.WriteStringValue(question);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        File.AppendAllText(writeBaselineFile, "\n");
        Console.WriteLine($"\nWrote the baseline to {writeBaselineFile}.");
    }

    var failed = false;
    if (baseline is not null)
    {
        Console.WriteLine();
        Console.WriteLine("Compared with the baseline (hybrid search):\n");
        var allQuestions = questions.Select(question => question.Text).ToHashSet();
        var moved = false;
        foreach (var metric in metrics)
        {
            var before = baseline.TryGetValue(metric, out var listed) ? listed.Where(allQuestions.Contains).ToHashSet() : [];
            var now = rightNow[metric].ToHashSet();
            var dropped = before.Where(question => !now.Contains(question)).ToList();
            var gained = now.Where(question => !before.Contains(question)).ToList();
            dropped.ForEach(question => Console.WriteLine($"- {metric}: no longer right: {question}"));
            gained.ForEach(question => Console.WriteLine($"- {metric}: now right: {question}"));
            moved |= dropped.Count + gained.Count > 0;
            if (dropped.Count > 1)
            {
                failed = true;
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"- {metric}: {dropped.Count} questions are no longer right, more than the 1 allowed."));
            }
        }

        if (!moved)
        {
            Console.WriteLine("Every question is right or wrong as in the baseline.");
        }
    }

    var below = minimums.Where(minimum => hybridCounts[minimum.Metric] < minimum.Count).ToList();
    if (below.Count > 0)
    {
        Console.WriteLine();
        below.ForEach(minimum => Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Below the minimum: hybrid search has {minimum.Metric} {hybridCounts[minimum.Metric]} of {questions.Count}, the minimum is {minimum.Count}.")));
        failed = true;
    }

    return failed ? 2 : 0;
}
finally
{
    foreach (var file in new[] { database, database + "-wal", database + "-shm" })
    {
        File.Delete(file);
    }
}

async Task<List<(string Page, string Full, double Score, int Tokens)>> SearchAsync(McpClient client, string query)
{
    var output = await CallAsync(client, "search_docs", new() { ["query"] = query, ["topK"] = Depth });
    var matches = hitLine.Matches(output);
    // A passage is its header line and its text, up to the next passage.
    return matches
        .Select((m, i) => (Page: Path.GetRelativePath(folder, m.Groups[2].Value).Replace('\\', '/'), Section: m.Groups[3].Value,
                           Score: double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture),
                           Text: output[m.Index..(i + 1 < matches.Count ? matches[i + 1].Index : output.Length)]))
        .Select(hit => (hit.Page, Full: hit.Section.Length == 0 ? hit.Page : $"{hit.Page} > {hit.Section}", hit.Score,
                        Tokens: tokenizer.CountTokens(hit.Text.Trim())))
        .ToList();
}

// How far the best passage's score is above the best passage from another page.
static double Gap(List<(string Page, string Full, double Score, int Tokens)> hits)
{
    if (hits.Count == 0)
    {
        return 0;
    }

    var other = hits.Find(hit => hit.Page != hits[0].Page);
    return other.Page is null ? hits[0].Score : hits[0].Score - other.Score;
}

// The middle 95% of the resampled results.
static string Interval(List<double> values, string format)
{
    var sorted = values.Order().ToList();
    var low = sorted[(int)Math.Floor(0.025 * (sorted.Count - 1))];
    var high = sorted[(int)Math.Ceiling(0.975 * (sorted.Count - 1))];
    return $"{low.ToString(format, CultureInfo.InvariantCulture)} to {high.ToString(format, CultureInfo.InvariantCulture)}";
}

static double Median(List<double> values)
{
    var sorted = values.Order().ToList();
    var middle = sorted.Count / 2;
    return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
}

static async Task<string> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
{
    var result = await client.CallToolAsync(tool, arguments);
    var text = string.Join('\n', result.Content.OfType<TextContentBlock>().Select(block => block.Text));
    if (result.IsError == true)
    {
        throw new InvalidOperationException($"{tool} failed: {text}");
    }

    return text;
}
