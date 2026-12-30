# Changelog

## 0.31.3 - 2026-12-30

- Word, PowerPoint, OpenDocument Text and OpenDocument Presentation keep table rows on one line when a cell contains a line break. Previously indexed files in these formats are read again after upgrading (#167, by @9jaDevo)

## 0.31.2 - 2026-12-30

- PowerPoint text keeps soft line breaks in titles, body text, tables and speaker notes, with one-line slide locations. Previously indexed presentations are read again after upgrading (#149, by @9jaDevo)

## 0.31.1 - 2026-12-29

- Markdown headings underlined with `=` or `-` now name their own sections, including in MDX and notebook Markdown cells. Existing files in these formats are read again after upgrading (#152, by @9jaDevo)
- The folder watcher now logs the names of files it skips because they exceed the size limit, including files that were removed from the index after growing too large (#159, by @9jaDevo)

## 0.31.0 - 2026-12-29

- `index_folder` and its dry run now name the supported files they skip because they are larger than 25 MB, including indexed files that grew past the limit and were removed (#151, by @Pybsama)

## 0.30.0 - 2026-12-28

- PDF pages starting a section beneath a repeated running header are named after that section, without removing the header text. Short PDFs and occasional headers are unchanged; previously indexed PDFs are read again after upgrading (#137, by @9jaDevo)
- LaTeX passages leave out citation keys, references, image commands and layout-only lines, while keeping formatting text, captions, footnotes and math. Existing LaTeX files are read again on the next index or sync (#139, by @AnkitPorwal04)

## 0.29.3 - 2026-12-28

- PDF passages keep their section name in results and citations, `Attention (page 4)`, but only the page number is embedded with them. Since 0.28.0 splits PDF pages between paragraphs, the embedded name no longer ranked answers higher on the arXiv evaluation, and a name carried over from an earlier page could make an unrelated passage look closer to a question. Keyword search still matches section names. PDFs that are already indexed are embedded again after upgrading

## 0.29.2 - 2026-12-28

- Hybrid search reads only the best keyword matches instead of sorting all of them: on 100,000 passages where most match the question, a search takes about 130 ms instead of 175 ms. Results are the same

## 0.29.1 - 2026-12-27

- Letter-spaced PDF text with kerned pairs, such as a heading "TOTAL VALUE", is no longer split into pieces ("TO TA L VA LUE"), and a letter-spaced two-letter word stays whole. 0.28.0 started adding the spaces that tightly justified lines miss, and it compared each gap with the narrower gap next to it; it now compares it with the median of the gaps around it. PDFs that are already indexed are read again after upgrading

## 0.29.0 - 2026-12-27

- A paragraph too long for one passage no longer gets a paragraph break in the middle of a sentence where it is cut. Passages already indexed change when their file does
- Chunks of several small files are embedded in one request instead of one request per file, so a folder of many short pages is indexed with fewer requests

## 0.28.0 - 2026-12-26

- PDF pages keep a blank line between paragraphs, so a long page is split into passages between paragraphs rather than in the middle of one
- Words in tightly justified PDF lines, as in papers made with LaTeX, are no longer run together ("Wheretheprojectionsare"). PDFs that are already indexed are read again after upgrading

## 0.27.0 - 2026-12-25

- A PDF page that starts with a new section is named after that section, instead of the section that ended on the page before. The bookmark has to point to its heading, as it does in PDFs from LibreOffice and LaTeX. PDFs that are already indexed are read again after upgrading
- `samples/handbook` has a PDF, `security-policy.pdf`, and the demo at the top of the README finds an answer in it
- The README says how long indexing takes, measured on the 1,005 files of the C# guide

## 0.26.0 - 2026-12-25

- When a release improves how a format is read, files of that format that are already in the index are read again on the next `index_folder` or when the server starts, even if they didn't change. Files of other formats are left alone, so they aren't embedded again. PDFs indexed before 0.25.0 are the first: they get their section names without having to be removed and indexed again. A dry run counts them as updated
- No new dependency

## 0.25.0 - 2026-12-25

- PDF passages are named after the section they are in, from the PDF's bookmarks, and keep their page: `Attention (page 4)`. LaTeX papers and PDFs exported from Word or LibreOffice have bookmarks. Pages before the first bookmark, and PDFs without bookmarks, stay `page 4`. A PDF already in the index keeps its old names until it changes; to rename its passages now, remove it with `remove_from_index` and index its folder again (#106, #108, by @AnkitPorwal04)
- Rich Text Format files (`.rtf`) from WordPad, Word, LibreOffice and macOS TextEdit are indexed as their text, with paragraph and line breaks, tabs, tables one row per line, Word's typographic punctuation and Unicode escapes, while fonts, colours, styles, metadata and pictures are left out (#68, #70, by @saurabhbhoir456)
- OpenDocument Presentations (`.odp`) are indexed slide by slide, cited as `Slide 3: Title`, with tables read row by row and speaker notes kept with their slide. Text in drawn shapes and grouped shapes is read too (#75, #85, by @saurabhbhoir456)
- LaTeX files (`.tex`) are split at `\chapter` and `\section` to `\subsubsection`, comments are removed (`\%` stays), and the `\title` names the text before the first heading. Text written on a heading's line (`\subsection{Optimizer} We used Adam...`) stays in its section, and a short title for the table of contents (`\section[Short]{Long title}`) is skipped (#80, #84, by @saurabhbhoir456)
- `index_folder` takes an optional `dryRun`, which reports what would be added, updated, left unchanged or removed, the total size of the files that would be read and up to 50 of them, without reading, embedding, storing or watching anything. Like a real run, it stops when the index was built with another embedding model (#42, #86, by @saurabhbhoir456)
- No new dependency

## 0.24.0 - 2026-12-24

- OpenDocument spreadsheets (`.ods`) are indexed one part per visible sheet, like Excel workbooks: each row is one line with its non-empty cells joined by ` | `, Calc's padding of empty cells and rows to the sheet's edge is skipped, and a long sheet starts every passage with its column names when its first row looks like a header. Formatted numbers such as `10.50 €`, `15%` and dates count as numbers for that check, and hidden sheets are skipped (#87, #104, by @Anilduz)
- MDX files (`.mdx`) leave out `import` and `export` lines, component tags on a line of their own and `{/* */}` comments outside code blocks, and keep tab labels and titles as text. Docusaurus heading ids (`## Deploy {/* #deploy */}`) are left out of section names, and `mdx-code-block` fences are read as MDX. Markdown files are unchanged (#101, #103, by @AnkitPorwal04)
- YouTube's automatic captions are indexed without their rolling repeated lines, so each sentence appears once instead of two or three times (#99, #102, by @sultanofficial717)
- No new dependency

## 0.23.0 - 2026-12-24

- CSV and TSV files are indexed one record per line, with cells joined by ` | `. CSV files separated by semicolons or tabs are recognized, and quoted cells can hold separators and line breaks. Like an Excel sheet, a long table starts every passage with its column names when its first row looks like a header (#91, #96, by @Rewaskc02-lang)
- WebVTT (`.vtt`) and SubRip (`.srt`) transcripts and subtitles are indexed as what was said: `<v Name>` speaker tags become `Name: `, consecutive cues from the same speaker are joined into one line, and timings, cue numbers, notes and styles are left out (#92, #97, by @Anilduz)
- No new dependency: CSV uses the parser that comes with .NET

## 0.22.0 - 2026-12-23

- A long Excel sheet is split between rows, and every passage starts with the sheet's column names when its first row looks like a header (no numbers in it, numbers in the rows below). A row far down a price list used to reach the embedding model and the assistant without saying what its numbers were. Workbooks already indexed keep their old passages until the file changes; to split one the new way now, remove it with `remove_from_index` and index its folder again (#94)
- No new dependency

## 0.21.0 - 2026-12-23

- Excel workbooks (`.xlsx`) are indexed one part per visible sheet, each row on one line with its non-empty cells joined by ` | `, and hidden sheets are skipped (#81, #83, by @saurabhbhoir456)
- HTML and EPUB tables are read one row per line, with cells joined by ` | ` like the Word, OpenDocument, PowerPoint and Excel readers do. A paragraph inside a cell, which LibreOffice and most editors write, no longer puts the cell on a line of its own (#89)
- The `index_folder` tool description lists every format it reads. It named 7 of them, and assistants read it to decide what the tool can index
- Tests read real files written by LibreOffice Writer, Impress and Calc, in `tests/DocsRagMcp.Tests/Fixtures` (#89)
- No new dependency

## 0.20.0 - 2026-12-22

- `list_sources` takes an optional `folder`, like `search_docs`, so it can list one part of the index instead of every file (#66, #71, by @saurabhbhoir456)
- Text before an EPUB chapter's first heading is named from the book's table of contents instead of the chapter's `<title>`, which is often just the book's title (#67, #72, by @saurabhbhoir456)
- Books without an EPUB 3 table of contents name their chapters from the EPUB 2 one (`toc.ncx`) instead (#76, #77, by @AnkitPorwal04)
- No new dependency

## 0.19.0 - 2026-12-22

- Org mode notes (`.org`) are indexed by heading, with the document title used for introductory text (#48, #62, by @VInthiranathan)
- PowerPoint tables are indexed in slide order, with each row kept on one line (#52, #61, by @VInthiranathan)
- PowerPoint speaker notes are indexed with the slide they describe (#54, #63, by @VInthiranathan)
- No new dependency

## 0.18.0 - 2026-12-18

- Search keeps the embeddings in memory between searches instead of reading every one from the index file each time. On 100,000 chunks, a search by meaning takes about 35 ms instead of 245 ms; results are the same. The copy is read again when the index changes, also from another server process. It takes about 3 KB per chunk with 768-dimension embeddings; `DOCSRAG_VECTOR_CACHE=false` turns it off (#56, #58)
- The server reads the embeddings into memory as it starts, in the background, so the first search doesn't wait for it. Reading them takes about 0.4 s on 100,000 chunks, or 2.4 s when the index file isn't in the operating system's cache, for example after a reboot (#59)
- `samples/bench/search-bench.cs` measures search time against index size, including the first search after a start (#57, #59)
- `CONTRIBUTING.md` says how to handle a conflict with `main` (#55)
- No new dependency

## 0.17.0 - 2026-12-17

- Jupyter notebooks (`.ipynb`) are indexed: Markdown and code cells in order, with Markdown headings as section names. Cell outputs and raw cells are left out (#49, #51, by @VInthiranathan)
- Markdown code blocks end only at a fence like the one that opened them, so a `~~~` line inside a ```` ``` ```` block, or a shorter fence inside a longer one, no longer ends the block early (#51)
- No new dependency

## 0.16.0 - 2026-12-17

- PowerPoint (`.pptx`) text shapes are indexed in presentation order and cited by slide number and title when available. Speaker notes are left out (#41, #43, by @Christiansada)
- No new dependency

## 0.15.0 - 2026-12-17

- EPUB (`.epub`) books are indexed in reading order, with XHTML headings as section names (#36, #44, by @VInthiranathan)
- reStructuredText (`.rst`) and AsciiDoc (`.adoc`) files are split at their headings, like Markdown: AsciiDoc `=`/`==`/`===` headings, and reStructuredText underlined (or overlined) headings, with the level from the order the underline styles first appear. Lines inside AsciiDoc `----` and `....` blocks are not headings (#16, #46, by @daocuong11)
- No new dependency

## 0.14.1 - 2026-12-17

- Security: updates Microsoft.Data.Sqlite, Microsoft.Extensions.Hosting and System.Numerics.Tensors to 11.0.1, so the server no longer depends on System.Text.Json 11.0.0, which is affected by two .NET denial-of-service vulnerabilities (CVE-2026-128145, GHSA-jhxf-6qff-p2jg, and CVE-2026-136570, GHSA-mr7c-36pq-2g89). Restoring the project also no longer fails with warning NU1903
- No new dependency

## 0.14.0 - 2026-12-08

- `index_folder` names the files that have no text to search, such as a scanned PDF without a text layer or an empty file. They used to be indexed with 0 chunks without a word, so search could never find them. `list_sources` shows them as "no text found", and the server logs a warning for each one, also when a watched folder is synced
- No new dependency

## 0.13.0 - 2026-12-08

- OpenDocument Text (`.odt`) files keep their lists and tables readable, as Word files do: list items become "- " lines with their paragraphs together, and table rows become cells separated by " | " (#38, by @VInthiranathan)

## 0.12.1 - 2026-12-04

- The README explains how to measure search quality on your own documents: the question file format, the command, and what the evaluations so far showed (#35)
- The server itself is unchanged

## 0.12.0 - 2026-12-04

- `index_folder` and `list_sources` name the words from `DOCSRAG_ALIASES` that no passage contains, for example after the documents renamed something, since the aliases that add them can't find anything
- `samples/eval/mcp-csharp-sdk-alias-guards.json`: 6 questions that use alias words in their other meaning. They showed that mapping "load balancer" and "HTTP headers" pushed right answers down, so the alias file for the SDK docs now has 3 lines, with the same results on the real questions
- The evaluation reports the gap between the best passage and the best passage from another page. On the handbook it separates 5 of the 6 questions without an answer, where the score alone separated 2. On the SDK docs it separates none
- No new dependency

## 0.11.1 - 2026-12-04

- `samples/eval/eval.cs` reports a 95% interval for each search mode and for its difference from hybrid search, from 10,000 resamples of the questions (bootstrap). Reranking's gain on the written SDK questions is +2 to +12, so it is real. On the real questions it is -2 to +6, so it may be no gain at all
- It also lists the questions that no search mode finds in the top 20. Their answer usually uses other words, which `DOCSRAG_ALIASES` can map
- No new dependency

## 0.11.0 - 2026-12-03

- `DOCSRAG_ALIASES` (`--aliases`): a text file of words people use for things the documents call something else, such as `middleware = filters`. When a question contains one of these words, the documents' terms are added to it before searching
- `samples/eval/mcp-csharp-sdk-aliases.txt`: with these 4 lines, hybrid search puts the right page first for 25 of the 30 real questions instead of 21, and finds all 30 in the top 20. The written SDK questions rank as before
- No new dependency

## 0.10.1 - 2026-12-03

- `samples/eval/mcp-csharp-sdk-real-questions.json`: 30 questions about the MCP C# SDK docs taken word for word from the titles of its GitHub discussions and issues, each with a link to where it was asked, and 5 the docs don't answer. Hybrid search puts the right page first for 21 of them and reranking for 23. The 3 it never finds use words the docs don't, such as "middleware" for filters
- `samples/eval/eval.cs` counts the tokens an assistant reads to reach the right page, with the GPT-4o tokenizer. On the SDK docs, reranking halves them (238 instead of 477 on average) and never puts the right page lower than 4th
- The README gives the results for 10 and 40 reranked passages. On the SDK docs they are the same as for 20. On the real questions, 40 brings 2 more right pages into the top 20 but puts one fewer first, so the default stays at 20
- The evaluation uses `Microsoft.ML.Tokenizers` to count tokens. The server has no new dependency

## 0.10.0 - 2026-12-03

- Index OpenDocument Text (`.odt`) files, splitting at outline levels 1 to 3 (#18)
- The release workflow keeps an existing GitHub release when it is re-run, so a release that failed while waiting for NuGet can finish with "Re-run failed jobs" (#25)
- README: a Contributors section
- No new dependency

## 0.9.0 - 2026-12-02

- Hybrid search no longer counts a match on very common words as a full keyword match. SQLite gives a word found in half of the passages or more a BM25 weight of 0.000001, and keyword scores were divided by the best one, so when only such words matched, the best match still got the full keyword score. Keyword scores are now divided by at least 0.01. On both evaluation sets, every question is ranked as before
- `samples/eval/eval.cs` asks for 20 passages and also reports how often the right page is among them (recall@20). These are the passages a reranker chooses from by default. On the SDK docs, hybrid search has the right page in the top 20 for all 22 questions, so the 3 that reranking still gets wrong are the reranker's own choices
- The evaluation sets have questions that the documents don't answer, 6 for the handbook and 5 for the SDK docs, and the evaluation reports the score of their best passage. A score cutoff can't tell them apart from answerable questions: on the SDK docs, the best of them scores 0.70, more than the median answerable question
- The evaluation warns when a rerank call fails or times out, since the search then keeps its normal order
- The README gives the time reranking takes on CPU: about 25 seconds for 20 passages on 4 cores, and 43 seconds on 2, which is over the 30-second limit (now configurable with `DOCSRAG_RERANK_TIMEOUT`)
- `DOCSRAG_RERANK_TIMEOUT` (`--rerank-timeout`): how long a rerank call may take, in seconds, before the normal ranking is used instead. Defaults to 30, must be at least 1 (#17)
- README: a configuration example for Jina reranking (#19)
- No new dependency

## 0.8.0 - 2026-11-26

- Optional reranking: `search_docs` can reorder its best passages with a cross-encoder model. Set `DOCSRAG_RERANK_ENDPOINT` (`--rerank-endpoint`) to any endpoint that speaks the Cohere-style `/rerank` API, such as llama.cpp's `llama-server --reranking` with `bge-reranker-v2-m3` for a fully local setup, or Cohere, Jina, vLLM or Infinity. `DOCSRAG_RERANK_MODEL` (`--rerank-model`) picks the model and `DOCSRAG_RERANK_API_KEY` is sent as a bearer token
- `DOCSRAG_RERANK_CANDIDATES` (`--rerank-candidates`): how many of the best passages are reranked, 20 by default (at least `topK`)
- Reranking is off unless the endpoint is set. When the reranker fails or takes longer than 30 seconds, a warning is logged and the usual order is kept. The score shown is still the cosine similarity
- `samples/eval/eval.cs` also measures hybrid search with reranking when `DOCSRAG_RERANK_ENDPOINT` is set. With `bge-reranker-v2-m3` on the SDK docs set, the right page comes first for 18 of 22 questions instead of 12, and the mean reciprocal rank goes from 0.66 to 0.88
- No new dependency

## 0.7.0 - 2026-11-26

- Indexed files are MCP resources. `resources/list` lists every indexed file with its `file://` URI, and `resources/read` returns Markdown and text files as they are on disk, and HTML, Word and PDF files as their extracted text (`text/markdown` or `text/plain`). Only files in the index that are still inside `DOCSRAG_ALLOWED_PATHS` can be read, and symbolic links are not followed. Clients are sent `notifications/resources/list_changed` when files are indexed, changed or removed
- The `folder` filter of `search_docs` also takes a single file, a `file://` resource URI or a path relative to the indexed folders (`api/v2`). When no indexed file is inside it, the search says so instead of returning nothing

## 0.6.0 - 2026-11-25

- Word support: `.docx` files are indexed (#1). Documents are split at their Title and Heading 1 to 3 paragraphs, including custom styles based on a heading and headings set with an outline level, and the document title from its properties names the text before the first heading. Headings are found by the built-in style names, so documents from non-English versions of Word work too. List items become `- ` lines and table rows `cell | cell` lines; deleted text from tracked changes and field codes are left out
- Word's `~$name.docx` lock files are skipped
- No new dependency: a `.docx` file is a zip of XML parts, read with the .NET base library

## 0.5.0 - 2026-11-25

- HTML support: `.html` and `.htm` files are indexed (#2). Pages are split at their `h1` to `h3` headings, and the page title names the text before the first heading. When the page marks its content with `<main>`, only that is read. Scripts, styles, navigation, hidden elements and the page's own header and footer are left out; a header inside an `article` or `main` element is kept, since it usually holds the title. Code blocks keep their indentation. The page's `<meta charset>` is respected
- New dependency: [AngleSharp](https://github.com/AngleSharp/AngleSharp) (MIT) to parse HTML

## 0.4.0 - 2026-11-25

- YAML front matter at the start of a Markdown file is no longer indexed, and its `title` is used as the section name of the text before the first heading. A `---` horizontal rule later in the file is kept. Files indexed before are cleaned up the next time they change (#3)
- `list_sources` starts with the index file, its size and the embedding model it was built with, for example `Index: /home/me/.docs-rag-mcp/index.db (12.4 MB), built with ollama/nomic-embed-text` (#4)

## 0.3.0 - 2026-11-24

- Watch mode: folders indexed with `index_folder` are remembered and watched. New, changed and deleted files are indexed automatically a couple of seconds after the folder goes quiet, and changes made while the server was stopped are picked up when it starts. Only files whose content changed are embedded again.
- `DOCSRAG_WATCH` (`--watch`): `true` (default), or `false` to index only when `index_folder` is called
- `list_sources` also lists the watched folders, and `remove_from_index` stops watching a folder it removes
- Indexes built with 0.2.0 work as they are; their folders are watched once they are indexed again with `index_folder`

## 0.2.0 - 2026-11-24

- Hybrid search: `search_docs` now blends vector similarity with keyword matching (SQLite FTS5 with BM25). When passages are about equally close in meaning, the one that uses the exact terms of the question, including in its heading, comes first. On the MCP C# SDK docs evaluation, the right page is now in the top 3 for 17 of 22 questions instead of 15; on the handbook evaluation every answer stays first.
- `DOCSRAG_SEARCH_MODE` (`--search-mode`): `hybrid` (default) or `vector` for the previous behaviour
- Indexes built with 0.1.0 get their keyword index the first time they're opened, without re-indexing
- `samples/eval/` measures search quality on two sets of questions with known answers

## 0.1.0 - 2026-11-23

First release.

- MCP tools: `index_folder`, `search_docs`, `list_sources` and `remove_from_index`
- Reads Markdown, plain-text and PDF files; Markdown is split at headings and PDFs by page
- Embeddings from Ollama, OpenAI (or any OpenAI-compatible API) and Azure OpenAI, with API key or Microsoft Entra ID sign-in
- Local SQLite index with incremental re-indexing based on file hashes
- `DOCSRAG_ALLOWED_PATHS` to limit which folders can be indexed
