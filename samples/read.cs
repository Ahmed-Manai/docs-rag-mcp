#:project ../src/DocsRagMcp/DocsRagMcp.csproj

// Shows how docs-rag-mcp reads files: the parts each file is split into, what each part is named
// (its section, slide, sheet or page), and its text. No embedding model or index is needed, so it
// is the quickest way to check a reader on real files before opening a pull request.
//
//   dotnet run samples/read.cs -- path/to/file.pdf path/to/folder
//   dotnet run samples/read.cs -- --full path/to/file.rtf
//
// A folder is read with the files in it and its subfolders that docs-rag-mcp would index. Long
// parts are shortened to their start and end unless --full is given.

using DocsRagMcp.Ingestion;

var full = args.Contains("--full");
var paths = args.Where(arg => arg != "--full").ToList();
if (paths.Count == 0)
{
    Console.Error.WriteLine("Usage: dotnet run samples/read.cs -- [--full] <file or folder>...");
    return 1;
}

var files = paths.SelectMany<string, string>(path => Directory.Exists(path)
        ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Where(DocumentReader.IsSupported).Order()
        : [path])
    .ToList();

var failed = 0;
foreach (var file in files)
{
    Console.WriteLine($"===== {file}");
    try
    {
        var parts = DocumentReader.Read(file);
        Console.WriteLine(parts.Count == 0
            ? "No text found."
            : $"{parts.Count} {(parts.Count == 1 ? "part" : "parts")}, {parts.Sum(part => part.Text.Length):N0} characters");

        foreach (var part in parts)
        {
            Console.WriteLine();
            Console.WriteLine($"--- {part.Location ?? "(no name)"}");
            if (part.RepeatedHeader is { } header)
            {
                Console.WriteLine($"    repeated in every passage: {header}");
            }

            Console.WriteLine(full || part.Text.Length <= 900
                ? part.Text
                : $"{part.Text[..400]}\n[... {part.Text.Length - 800:N0} characters ...]\n{part.Text[^400..]}");
        }
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"Could not read it: {ex.GetType().Name}: {ex.Message}");
    }

    Console.WriteLine();
}

return failed == 0 ? 0 : 2;
