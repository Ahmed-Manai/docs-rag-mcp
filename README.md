<p align="center">
  <img src="assets/logo.png" alt="docs-rag-mcp logo" width="120">
</p>

# docs-rag-mcp

[![CI](https://github.com/Ahmed-Manai/docs-rag-mcp/actions/workflows/ci.yml/badge.svg)](https://github.com/Ahmed-Manai/docs-rag-mcp/actions/workflows/ci.yml)
[![Search quality](https://github.com/Ahmed-Manai/docs-rag-mcp/actions/workflows/search-quality.yml/badge.svg)](https://github.com/Ahmed-Manai/docs-rag-mcp/actions/workflows/search-quality.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![MCP](https://img.shields.io/badge/MCP-server-black)
[![NuGet](https://img.shields.io/nuget/v/DocsRagMcp?logo=nuget)](https://www.nuget.org/packages/DocsRagMcp)

[![Ahmed-Manai/docs-rag-mcp MCP server](https://glama.ai/mcp/servers/Ahmed-Manai/docs-rag-mcp/badges/card.svg)](https://glama.ai/mcp/servers/Ahmed-Manai/docs-rag-mcp)

<!-- mcp-name: io.github.Ahmed-Manai/docs-rag-mcp -->

An [MCP](https://modelcontextprotocol.io) server, written in C#, that lets Claude, GitHub Copilot, Cursor and other AI assistants search **your own documents** with retrieval-augmented generation (RAG).

Point it at a folder of Markdown, reStructuredText, AsciiDoc, Org mode, LaTeX, Jupyter notebooks, text, HTML, Word, OpenDocument Text, OpenDocument Presentations, OpenDocument Spreadsheets, EPUB, PowerPoint, Excel, CSV, TSV, WebVTT/SRT transcripts, Rich Text Format or PDF files. It splits them into passages, turns each passage into an embedding, and stores everything in a local SQLite file. When you ask your assistant a question, it calls `search_docs`, gets back the most relevant passages with their file and section, and answers from them.

![A terminal runs samples/smoke.cs: index_folder indexes the sample handbook, then search_docs answers "I left my work phone in a taxi. Who do I call?" with page 2 of security-policy.pdf, named after its section "Lost or stolen devices"](assets/demo.gif)

<sub>The two calls an assistant makes, run from a terminal with <code>samples/smoke.cs</code> and Ollama. In Claude, Copilot or Cursor, the assistant makes them for you and answers from the passages.</sub>

- **Runs fully local** with [Ollama](https://ollama.com), or uses OpenAI or Azure OpenAI embeddings
- **One file, no database server**: the index is a single SQLite file
- **Incremental**: re-indexing only embeds files that changed, or whose format a newer release reads better, and drops files you deleted
- **Stays in sync**: indexed folders are watched, so new, edited and deleted files are picked up on their own, even changes made while the server was stopped
- **Cites its sources**: every passage comes with its file path and heading, slide or PDF page, and PDF pages are named after their section when the PDF has bookmarks: `Attention (page 4)`
- **Indexed files are MCP resources**: clients can list them and attach a whole document to the conversation
- **Keeps each format's structure**: headings, slides, sheets and PDF pages become the section a passage is cited under. See [Supported formats](#supported-formats)
- **Hybrid search**: ranks by meaning and by keywords, so exact terms such as API names and error codes are found too
- **Optional reranking**: a cross-encoder model, run locally with llama.cpp or as a service such as Cohere or Jina, can reorder the best passages
- **Safe by default for shared machines**: you can limit which folders it may read

## Example

With the [sample handbook](samples/handbook) indexed, asking *"Can I spend a month working from Spain?"* returns:

```text
2 passages for "Can I spend a month working from Spain?":

[1] samples/handbook/remote-work.md > Working from another country (score 0.71)
## Working from another country

You can work from another country for up to 30 days a year. Tell your manager and HR
two weeks in advance, because some countries need paperwork for tax and insurance.

[2] samples/handbook/remote-work.md > Remote work (score 0.57)
...
```

Neither "Spain" nor "month" appears in the document. The search matches on meaning, not keywords.

## Supported formats

| Format | Split at, and cited as | Details |
|---|---|---|
| Markdown (`.md`, `.markdown`, `.mdx`) | Headings | YAML front matter from Jekyll, Hugo, Docusaurus or Obsidian is left out, and its `title` names the text before the first heading. MDX component syntax and imports are left out |
| reStructuredText, AsciiDoc, Org mode (`.rst`, `.adoc`, `.org`) | Headings | |
| LaTeX (`.tex`) | `\chapter` and `\section` to `\subsubsection`; the `\title` names the text before the first heading | Comments, citations, references, images and layout-only lines are left out, formatting commands such as `\emph{}` keep their text, math stays as LaTeX, and `\input` files are indexed on their own |
| Jupyter notebooks (`.ipynb`) | Markdown headings | Code cells stay with the surrounding text, and cell outputs are skipped |
| HTML (`.html`, `.htm`) | Headings | Scripts, styles, menus, headers and footers are left out, and tables are read one row per line. Works for saved web pages and generated docs sites |
| Word (`.docx`) | Title and Heading 1 to 3 paragraphs, in any language version of Word | Lists and tables stay readable |
| OpenDocument Text (`.odt`) | Outline levels 1 to 3 | Lists and tables stay readable |
| EPUB (`.epub`) | Chapters in reading order, then headings | Text before a chapter's first heading is named from the book's table of contents (EPUB 3 or EPUB 2) |
| PowerPoint (`.pptx`) | Slides, cited by number and title | Text shapes in presentation order, tables one row per line, and speaker notes after the slide they belong to |
| OpenDocument Presentation (`.odp`) | Slides, cited as `Slide 3: Title` | Text boxes, drawn shapes and groups, tables one row per line, and speaker notes after the slide they belong to |
| Excel (`.xlsx`), OpenDocument Spreadsheet (`.ods`) | Sheets, cited as `Sheet: name` | Hidden sheets are skipped. Each row is one line, with its non-empty cells joined by ` \| `. A long sheet is split between rows, and each passage starts with the column names when the first row is a header |
| CSV, TSV (`.csv`, `.tsv`) | One part per file | One line per row. CSV recognizes comma, semicolon and tab separators, and quoted cells can contain separators or line breaks. Long tables repeat the header like sheets |
| WebVTT, SubRip (`.vtt`, `.srt`) | One part per file | Only the spoken text is kept, `<v Name>` speaker tags become `Name: `, and consecutive cues from the same speaker are joined into one line |
| Rich Text Format (`.rtf`) | One part per file | Text from WordPad, Word, LibreOffice or macOS TextEdit, with tables one row per line |
| PDF (`.pdf`) | Pages, named after their section when the PDF has bookmarks: `Attention (page 4)` | Scanned PDFs have no text to search, and indexing names them |
| Text (`.txt`) | One part per file | |

Every part is then cut into overlapping passages, breaking at paragraph boundaries when it can, as described in [Design notes](#design-notes).

## How it works

```mermaid
flowchart LR
    A[AI assistant<br/>Claude, Copilot, Cursor] -- MCP over stdio --> B[docs-rag-mcp]
    B -- index_folder --> C[Read .md / .ipynb / .rst / .adoc / .org / .tex / .txt / .html / .vtt / .srt / .docx / .odt / .odp / .ods / .epub / .pptx / .xlsx / .csv / .tsv / .pdf / .rtf<br/>split by heading, slide or page<br/>chunk with overlap]
    C --> D[Embedding model<br/>Ollama, OpenAI, Azure OpenAI]
    D --> E[(SQLite<br/>chunks + vectors)]
    B -- search_docs --> D
    E -- cosine similarity, top K --> B
```

## Quick start (local, with Ollama)

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Ollama](https://ollama.com/download). Pull the embedding model once:

```bash
ollama pull nomic-embed-text
```

The server is published on [NuGet](https://www.nuget.org/packages/DocsRagMcp) and in the [MCP Registry](https://registry.modelcontextprotocol.io) as `io.github.Ahmed-Manai/docs-rag-mcp`. `dnx`, which comes with .NET 10, downloads and starts it, so there is nothing else to install. Add it to your assistant in one click:

[![Install in VS Code](https://img.shields.io/badge/VS_Code-Install_docs--rag-0098FF?logo=visualstudiocode&logoColor=white)](https://insiders.vscode.dev/redirect/mcp/install?name=docs-rag&inputs=%5B%7B%22type%22%3A%22promptString%22%2C%22id%22%3A%22docs-folder%22%2C%22description%22%3A%22Folder%20with%20the%20documents%20the%20server%20may%20index%22%7D%5D&config=%7B%22type%22%3A%22stdio%22%2C%22command%22%3A%22dnx%22%2C%22args%22%3A%5B%22DocsRagMcp%22%2C%22--yes%22%5D%2C%22env%22%3A%7B%22DOCSRAG_ALLOWED_PATHS%22%3A%22%24%7Binput%3Adocs-folder%7D%22%7D%7D)
[![Install in VS Code Insiders](https://img.shields.io/badge/VS_Code_Insiders-Install_docs--rag-24bfa5?logo=visualstudiocode&logoColor=white)](https://insiders.vscode.dev/redirect/mcp/install?name=docs-rag&inputs=%5B%7B%22type%22%3A%22promptString%22%2C%22id%22%3A%22docs-folder%22%2C%22description%22%3A%22Folder%20with%20the%20documents%20the%20server%20may%20index%22%7D%5D&config=%7B%22type%22%3A%22stdio%22%2C%22command%22%3A%22dnx%22%2C%22args%22%3A%5B%22DocsRagMcp%22%2C%22--yes%22%5D%2C%22env%22%3A%7B%22DOCSRAG_ALLOWED_PATHS%22%3A%22%24%7Binput%3Adocs-folder%7D%22%7D%7D&quality=insiders)
[![Install in Cursor](https://img.shields.io/badge/Cursor-Install_docs--rag-000000?logo=cursor&logoColor=white)](https://cursor.com/install-mcp?name=docs-rag&config=eyJjb21tYW5kIjoiZG54IiwiYXJncyI6WyJEb2NzUmFnTWNwIiwiLS15ZXMiXX0%3D)

VS Code asks which folder the server may read. The Cursor button lets it read any folder: to limit it, add `DOCSRAG_ALLOWED_PATHS` to its entry in `~/.cursor/mcp.json`, as shown below.

Or add it by hand:

<details open>
<summary><b>Claude Desktop</b></summary>

In `claude_desktop_config.json` (Settings > Developer > Edit Config):

```json
{
  "mcpServers": {
    "docs-rag": {
      "command": "dnx",
      "args": ["DocsRagMcp", "--yes"],
      "env": {
        "DOCSRAG_ALLOWED_PATHS": "/path/to/your/notes"
      }
    }
  }
}
```

</details>

<details>
<summary><b>VS Code (GitHub Copilot)</b></summary>

In `.vscode/mcp.json`:

```json
{
  "servers": {
    "docs-rag": {
      "type": "stdio",
      "command": "dnx",
      "args": ["DocsRagMcp", "--yes"],
      "env": {
        "DOCSRAG_ALLOWED_PATHS": "${workspaceFolder}"
      }
    }
  }
}
```

</details>

<details>
<summary><b>Cursor</b></summary>

In `~/.cursor/mcp.json`, use the same `mcpServers` block as for Claude Desktop.

</details>

<details>
<summary><b>Claude Code</b></summary>

```bash
claude mcp add docs-rag -e DOCSRAG_ALLOWED_PATHS=/path/to/your/notes -- dnx DocsRagMcp --yes
```

</details>

<details>
<summary><b>From source</b></summary>

```bash
git clone https://github.com/Ahmed-Manai/docs-rag-mcp.git
cd docs-rag-mcp
dotnet build -c Release
```

Then use `"command": "dotnet"` with `"args": ["run", "--no-build", "-c", "Release", "--project", "/path/to/docs-rag-mcp/src/DocsRagMcp"]`.

</details>

Now ask your assistant: *"Index my notes in /path/to/your/notes"*, then ask questions about them.

### Try it on the sample handbook

No documents at hand? The repository comes with a short employee handbook, three Markdown files and a PDF:

```bash
git clone https://github.com/Ahmed-Manai/docs-rag-mcp.git
```

Allow `docs-rag-mcp/samples/handbook` in `DOCSRAG_ALLOWED_PATHS`, then ask your assistant:

1. *"Index the folder /path/to/docs-rag-mcp/samples/handbook"*
2. *"Can I spend a month working from Spain?"*

It answers from the "Working from another country" section of `remote-work.md`, as in the [example](#example) above. Ask *"I left my work phone in a taxi. Who do I call?"* and it answers from page 2 of `security-policy.pdf`, which the PDF's bookmarks name "Lost or stolen devices".

## Tools

| Tool | What it does |
|------|--------------|
| `index_folder` | Indexes the Markdown, reStructuredText, AsciiDoc, Org mode, LaTeX, Jupyter notebooks, text, HTML, Word, OpenDocument Text, OpenDocument Presentations, OpenDocument Spreadsheets, EPUB, PowerPoint, Excel, CSV, TSV, WebVTT/SRT transcripts, Rich Text Format and PDF files in a folder and its subfolders. Unchanged files are skipped and deleted files are removed. Files that couldn't be read, and files with no text to search such as scanned PDFs, are named. The folder is then watched and kept in sync. Optional `dryRun` reports what would be added, updated, left unchanged or removed, and which files would be read, without indexing, embedding or watching anything. |
| `search_docs` | Returns the passages closest in meaning to a question, with file, section and score. Optional `topK` (1-20) and `folder`, which limits the search to part of the index (see below). |
| `list_sources` | Shows where the index is, its size and the embedding model that built it, then lists the indexed files with their number of chunks, or "no text found", and when they were indexed, and the watched folders. An optional `folder` limits the list to one part of the index, the same way `search_docs` limits a search. |
| `remove_from_index` | Removes a file, or every file in a folder, from the index, and stops watching the folder. Files on disk are never touched. |

`search_docs` and `list_sources` are marked read-only and `remove_from_index` destructive, so clients can decide when to ask you for confirmation.

### Searching part of the index

`folder` accepts any of these, and only files inside it are scored, both by meaning and by keywords:

- an absolute path of a folder or a single file, such as `/home/me/notes/api`
- a resource URI, such as `file:///home/me/notes/api/auth.md`
- a path relative to the indexed folders, such as `api/v2`: it matches that subfolder in every indexed folder that has one

If no indexed file is inside it, `search_docs` says so instead of returning unrelated passages.

## Resources

Every indexed file is also an [MCP resource](https://modelcontextprotocol.io/specification/2025-11-25/server/resources), so clients that support resources (for example Claude Desktop and VS Code) can list the files and attach a whole document to the conversation, not only the passages `search_docs` finds.

| Field | Value |
|---|---|
| URI | The file's `file://` URI, for example `file:///home/me/notes/handbook/travel.md` or `file:///C:/Users/me/notes/handbook/travel.md` |
| Name | The indexed folder and the path inside it, for example `handbook/travel.md` |
| Content | Markdown and text files as they are on disk. Jupyter notebooks, LaTeX, HTML, Word, OpenDocument Text, OpenDocument Presentations, OpenDocument Spreadsheets, EPUB, PowerPoint, Excel, CSV, TSV, Rich Text Format and PDF files as the text extracted for the index, with PDF pages marked `[Section (page 2)]` when bookmarks name the section, or `[page 2]` otherwise |
| MIME type | `text/markdown` for Markdown files, `text/plain` for everything else |

The list follows the index: when files are indexed, changed or removed, the server sends `notifications/resources/list_changed`.

Only files that are in the index can be read. A file that is not indexed, was deleted, has become a symbolic link (or sits in a folder that has), or is no longer inside `DOCSRAG_ALLOWED_PATHS` is refused, even if its URI is valid.

## Configuration

Settings come from environment variables (or the matching command-line switch, such as `--provider`).

| Variable | Default | Description |
|----------|---------|-------------|
| `DOCSRAG_PROVIDER` | `ollama` | `ollama`, `openai` or `azure` |
| `DOCSRAG_MODEL` | `nomic-embed-text` (Ollama), `text-embedding-3-small` (OpenAI) | Embedding model, or the **deployment name** for Azure OpenAI |
| `DOCSRAG_ENDPOINT` | `http://localhost:11434` (Ollama) | Required for Azure OpenAI. For OpenAI, set it to use any OpenAI-compatible API |
| `DOCSRAG_API_KEY` | | OpenAI or Azure OpenAI key. Read from the environment only, never from the command line |
| `DOCSRAG_ALLOWED_PATHS` | any folder | Folders the server may index, separated by `;` on Windows and `:` on macOS and Linux |
| `DOCSRAG_DATABASE` | `~/.docs-rag-mcp/index.db` | Where the index is stored |
| `DOCSRAG_CHUNK_SIZE` | `1200` | Maximum characters per chunk |
| `DOCSRAG_CHUNK_OVERLAP` | `200` | Characters repeated between consecutive chunks |
| `DOCSRAG_SEARCH_MODE` | `hybrid` | `hybrid` combines keyword and vector ranking; `vector` uses vector similarity only |
| `DOCSRAG_VECTOR_CACHE` | `true` | Keep the embeddings in memory between searches, about 3 KB per chunk with 768-dimension embeddings. On 100,000 chunks, a search by meaning is about 7 times faster; results are the same. Set to `false` to read them from the index file on every search |
| `DOCSRAG_WATCH` | `true` | Watch indexed folders and index changes automatically. Set to `false` to index only when `index_folder` is called |
| `DOCSRAG_RERANK_ENDPOINT` | off | URL of a rerank endpoint, such as `http://localhost:8012/v1/rerank`. Setting it turns on [reranking](#reranking) |
| `DOCSRAG_RERANK_MODEL` | | Reranking model, for services that serve several, such as `rerank-v3.5` (Cohere) or `jina-reranker-v2-base-multilingual` (Jina) |
| `DOCSRAG_RERANK_API_KEY` | | Key for the rerank service, sent as a bearer token. Read from the environment only, never from the command line |
| `DOCSRAG_RERANK_CANDIDATES` | `20` | How many of the best passages are sent to the reranker, from 1 to 100. At least `topK` are always sent |
| `DOCSRAG_RERANK_TIMEOUT` | `30` | How long a rerank call may take, in seconds, before the normal ranking is used instead. Must be at least 1 |
| `DOCSRAG_ALIASES` | none | A text file of words people use for things your documents call something else, such as `middleware = filters`. See [Aliases](#aliases) |

### OpenAI

```json
"env": {
  "DOCSRAG_PROVIDER": "openai",
  "DOCSRAG_API_KEY": "sk-..."
}
```

### Azure OpenAI

```json
"env": {
  "DOCSRAG_PROVIDER": "azure",
  "DOCSRAG_ENDPOINT": "https://my-resource.openai.azure.com/",
  "DOCSRAG_MODEL": "my-embedding-deployment"
}
```

Without `DOCSRAG_API_KEY`, the server signs in with Microsoft Entra ID through `DefaultAzureCredential` (`az login`, Visual Studio, managed identity...). Your account needs the **Cognitive Services OpenAI User** role on the resource.

### LM Studio, vLLM and other OpenAI-compatible servers

```json
"env": {
  "DOCSRAG_PROVIDER": "openai",
  "DOCSRAG_ENDPOINT": "http://localhost:1234/v1",
  "DOCSRAG_MODEL": "text-embedding-nomic-embed-text-v1.5"
}
```

### Reranking

Reranking is off by default. When it is on, `search_docs` first ranks the passages as usual, then sends the best ones (20 by default) with the question to a cross-encoder model, and returns them in the model's order. A cross-encoder reads the question and the passage together, so it can tell which passage actually answers the question better than comparing two embeddings can, but it is too slow to run over the whole index.

docs-rag-mcp calls any endpoint that speaks the `/rerank` API that Cohere introduced, which Jina, llama.cpp, vLLM, Infinity and LocalAI also use. To stay local, serve a reranking model with [llama.cpp](https://github.com/ggml-org/llama.cpp):

```bash
llama-server -hf gpustack/bge-reranker-v2-m3-GGUF:Q4_K_M --reranking --port 8012 -c 8192 -b 8192 -ub 8192
```

```json
"env": {
  "DOCSRAG_RERANK_ENDPOINT": "http://localhost:8012/v1/rerank"
}
```

Or use a hosted service such as Cohere:

```json
"env": {
  "DOCSRAG_RERANK_ENDPOINT": "https://api.cohere.com/v2/rerank",
  "DOCSRAG_RERANK_MODEL": "rerank-v3.5",
  "DOCSRAG_RERANK_API_KEY": "..."
}
```

For [Jina AI](https://jina.ai/reranker/), set the endpoint, model and your Jina API key:

```json
"env": {
  "DOCSRAG_RERANK_ENDPOINT": "https://api.jina.ai/v1/rerank",
  "DOCSRAG_RERANK_MODEL": "jina-reranker-v2-base-multilingual",
  "DOCSRAG_RERANK_API_KEY": "..."
}
```

If the reranker can't be reached, answers with an error or takes longer than `DOCSRAG_RERANK_TIMEOUT` (30 seconds by default), the server logs a warning and returns the passages in their usual order, so a search never fails because of it. On CPU, reranking 20 passages with `bge-reranker-v2-m3` (Q4_K_M) took about 25 seconds on 4 cores and 43 seconds on 2. On a slow machine, raise `DOCSRAG_RERANK_TIMEOUT`, lower `DOCSRAG_RERANK_CANDIDATES`, or use a GPU or a hosted service. The score shown next to each passage is still its cosine similarity, not the reranker's score.

### Aliases

Search can't find a page when the question uses a word the documents never do, for example "middleware" when the documents say "filters". Reranking doesn't help, because it only reorders the passages that were found. `DOCSRAG_ALIASES` (`--aliases`) points to a text file that maps the words people use to the words in your documents:

```text
# words people use = words in the documents
middleware, interceptor = filters
in-proc, in-process = in-memory transport
```

When a question contains a word or phrase from the left side, as a whole word and in any case, the words on the right are added to it before searching, so vector search, keyword search and reranking all see them. Lines that start with `#` are comments. The file is read when the server starts. [`samples/eval/mcp-csharp-sdk-aliases.txt`](samples/eval/mcp-csharp-sdk-aliases.txt) is the one used for the MCP C# SDK docs [below](#measuring-search-quality).

An alias can also hurt, because a word can mean something else in another question: in a question about ASP.NET Core authentication, "middleware" means the HTTP pipeline, not the SDK's filters. Keep the left side specific, and test each line with a few questions that use the word in its other meaning, like [`samples/eval/mcp-csharp-sdk-alias-guards.json`](samples/eval/mcp-csharp-sdk-alias-guards.json). When no passage contains the words on the right of an alias, for example after the documents renamed something, `index_folder` and `list_sources` say so.

## Privacy and security

- With Ollama, documents and questions never leave your machine. If you turn on reranking with a hosted service, the question and the best passages are sent to it.
- The server only **reads** your files. The only file it writes is the index.
- Resources only serve files that are in the index and still inside `DOCSRAG_ALLOWED_PATHS`. A URI can't be used to read any other file.
- Set `DOCSRAG_ALLOWED_PATHS` so an assistant can't index folders you didn't intend, such as your home folder. Paths are resolved before they are checked, so `docs/../secrets` doesn't get around it.
- Hidden folders (`.git`, `.ssh`, ...), symbolic links and `node_modules`, `bin` and `obj` folders are skipped.
- An index remembers which embedding model built it. Searching it with a different model is refused instead of silently returning wrong results.

## Design notes

The article [I built a local RAG server for Claude and Copilot in C#. Here is what I learned about search.](https://dev.to/ahmed_manai/i-built-a-local-rag-server-for-claude-and-copilot-in-c-here-is-what-i-learned-about-search-2h3) walks through these choices and what they changed in the search results.

- **Chunking follows the document's structure.** Markdown, LaTeX, HTML, Word, OpenDocument Text and EPUB documents are split at headings, PowerPoint and OpenDocument presentations by slide and PDFs by page, named after their bookmarks, before being cut into chunks, so every passage knows where it came from. Chunks break at paragraph boundaries when they can, and overlap a little so an idea that spans two chunks can still be found.
- **Each chunk is embedded with its context.** The text sent to the embedding model starts with the file name and heading (for example `travel-and-expenses.md > Hotels`). A short passage like "220 EUR in Paris" then still matches a question about hotel budgets.
- **Exact cosine search, with the vectors in memory.** Vectors are stored as blobs in SQLite and compared with `TensorPrimitives.CosineSimilarity`, which uses SIMD, so no native vector extension is needed. Reading the blobs back from SQLite was about two thirds of a search's time, so the server keeps a copy in one array, read in the background as it starts and again after the index changes. A generation number in the index file, bumped by every write, tells when the copy is out of date, also when another server process changed the file. On 100,000 chunks (768 dimensions, about 290 MB in memory), a search by meaning takes about 35 ms instead of 245 ms. A hybrid search, with keywords, takes about 130 ms there when nearly every passage matches the question's words, most of it SQLite scoring each match with BM25; real questions match far fewer passages. Exact search stays fast well beyond personal and team document sets, so an approximate vector index is only on the roadmap for much larger ones. For scale, the whole Azure documentation, 15,589 Markdown files, makes about 257,000 chunks; at 300,000 chunks a search by meaning takes about 90 ms on 2 cores, and the vectors take about 880 MB of memory. The measurements are in [#56](https://github.com/Ahmed-Manai/docs-rag-mcp/issues/56), and `samples/bench/search-bench.cs` repeats them.
- **Hybrid ranking.** Embeddings are good at meaning but can miss exact terms: in testing, "require a login" matched a page about *logging*. Each chunk is therefore also indexed with SQLite's built-in FTS5 full-text search (porter stemming, headings weighted twice as much as body text). A search scores the candidates both ways, scales both scores to 0..1 and blends them 90% meaning, 10% keywords. Keywords settle close calls without outvoting a clearly better meaning match. Keyword scores are divided by the best one, but never by less than 0.01: SQLite gives a word found in half of the passages or more a weight of 0.000001, so without that floor, a match on only such words would still count as a full keyword match. Reciprocal rank fusion was tried first, but it let any passage that shared a word with the question beat the best meaning match, and it pushed correct answers down on plain-language questions. The score shown next to each passage is still the cosine similarity.
- **Reranking is an optional last step.** A cross-encoder judges relevance better than embeddings but has to read every passage with the question, so it only reorders the best candidates (20 by default) after the normal ranking, and it sees the same file name and heading as the embedding model. It is reached over HTTP with the `/rerank` request that Cohere, Jina, llama.cpp, vLLM and others share, so it runs locally or as a service without adding a model runtime to the server: ONNX Runtime would add tens of megabytes of native libraries for each platform plus a tokenizer, and asking a chat model to rank passages is slower and less consistent than a model trained for it. The reranker's scores only decide the order; the score shown stays the cosine similarity, so it reads the same with and without reranking. Any failure keeps the normal order.
- **Embedding is where indexing time goes.** Measured on the C# guide from [dotnet/docs](https://github.com/dotnet/docs/tree/main/docs/csharp) (1,005 Markdown files, 4.9 million characters, 6,699 passages) with Ollama and `nomic-embed-text` on a cloud machine with 4 vCPUs and no GPU:

  | Step | Time |
  |---|---|
  | Reading, hashing and splitting every file | 0.4 s |
  | First `index_folder`, with embedding | 39 min (2.9 passages a second) |
  | `index_folder` again, nothing changed | 0.2 s |
  | Server start on the finished index (35 MB) | 1.3 s |
  | `search_docs`, including embedding the question | 50 to 80 ms |

  The server added less than 10% to the time Ollama took to embed the same passages on its own. Sending 1, 4 or 32 passages per request made no difference on a CPU, and 2 vCPUs were about half as fast as 4, so a GPU or a hosted model is what makes the first index faster. Passages go 32 to a request, and the passages of small files share requests, so the guide takes 210 requests instead of at least one per file. That counts with hosted APIs, which add a round trip to every request and limit requests per minute. `samples/bench/index-bench.cs` times a first index and counts its requests. Only the first index is slow: after that, only changed files are embedded again.
- **Content hashes make re-indexing cheap.** Each file's SHA-256 is stored, so running `index_folder` again only calls the embedding model for files that changed.
- **Watching reuses the same sync.** Indexed folders are stored in the index and watched with `FileSystemWatcher`. Events only say *that* something changed: they arrive in bursts, can be lost when too many come at once, and differ between Windows, macOS and Linux. So instead of handling events one by one, the watcher waits until the folder has been quiet for 2 seconds and then runs the normal sync, which uses the content hashes to re-embed only what changed. When the server starts, it runs that sync once per folder to catch up on changes made while it was stopped. Changes in hidden and skipped folders, and to the index file itself, are ignored.
- **Provider-agnostic.** The server depends only on `IEmbeddingGenerator` from [Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai). Supporting another provider means changing one factory class.

## Development

```bash
dotnet build
dotnet test
```

The tests use a deterministic fake embedding model, so they need no network. A few of them start the real server process and talk to it over MCP, the way an assistant does.

To check everything against a real model (Ollama by default):

```bash
dotnet run samples/smoke.cs -- "How much can I spend on a hotel in Paris?"
```

To see how a file is split and what each passage is named, without an embedding model:

```bash
dotnet run samples/read.cs -- path/to/report.pdf
```

### Measuring search quality

`samples/eval/` holds five sets of questions with known answers. The evaluation indexes the documents once and asks every question in both search modes, for 20 passages each time:

- `handbook.json`: 14 employee questions about the sample handbook, each with the section that answers it, and 6 about topics the handbook doesn't cover. Most use different words from the handbook.
- `mcp-csharp-sdk-docs.json`: 22 developer questions about the [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) documentation (30 pages, 556 chunks), each with the page that answers it, and 5 about topics the docs don't cover.
- `mcp-csharp-sdk-real-questions.json`: 30 questions about the same docs that developers actually asked, copied word for word from the titles of the SDK's GitHub discussions and issues, typos included. Each has the page that answers it and a link to where it was asked, and 5 more real questions aren't covered by the docs.
- `mcp-csharp-sdk-alias-guards.json`: 6 questions that use words from the [alias file](samples/eval/mcp-csharp-sdk-aliases.txt) in their other meaning, to run with and without `DOCSRAG_ALIASES`.
- `arxiv-papers.json`: 28 questions about three machine learning papers as PDFs from arXiv, each with the page that answers it, and 3 the papers don't answer. Two of the papers have bookmarks and BERT has none, so it measures what [section names](#pdf-section-names) do for search. It is the only set of PDFs, so it is the one that notices a change in how PDF text is read.

When `DOCSRAG_RERANK_ENDPOINT` is set, it also measures hybrid search with [reranking](#reranking).

```bash
dotnet run samples/eval/eval.cs -- samples/eval/handbook.json .

git clone https://github.com/modelcontextprotocol/csharp-sdk /tmp/csharp-sdk
git -C /tmp/csharp-sdk checkout 64cfd66b147553d8cf953f9e2a374aae96014968
dotnet run samples/eval/eval.cs -- samples/eval/mcp-csharp-sdk-docs.json /tmp/csharp-sdk --details
dotnet run samples/eval/eval.cs -- samples/eval/mcp-csharp-sdk-real-questions.json /tmp/csharp-sdk --details

mkdir /tmp/papers
curl -L -o /tmp/papers/attention.pdf https://arxiv.org/pdf/1706.03762v7
curl -L -o /tmp/papers/rag.pdf https://arxiv.org/pdf/2005.11401v4
curl -L -o /tmp/papers/bert.pdf https://arxiv.org/pdf/1810.04805v2
dotnet run samples/eval/eval.cs -- samples/eval/arxiv-papers.json /tmp/papers --details
```

The [Search quality](.github/workflows/search-quality.yml) workflow runs the handbook, the written SDK questions and the arXiv papers on every pull request that changes the source, and fails if hybrid search gets fewer right than in the tables below, less one. A count can hide a swap, one question dropping while another climbs, so each set also has a `.baseline.json` file listing which questions hybrid search gets right. The job summary names every question that moved, and the check fails when more than one question that was right no longer is. A change that moves questions on purpose runs the evaluation with `--write-baseline` to update the file. The real questions add about 3 minutes to the check, so they run every Monday and when the workflow is started by hand.

Results with Ollama and `nomic-embed-text`, measured with 0.9.0:

| Search mode | Handbook: right section first | SDK docs: right page first | SDK docs: right page in the top 3 | SDK docs: right page in the top 20 | SDK docs: mean reciprocal rank |
|---|---|---|---|---|---|
| `vector` | 14 of 14 | 11 of 22 | 15 of 22 | 21 of 22 | 0.61 |
| `hybrid` | 14 of 14 | 12 of 22 | 17 of 22 | 22 of 22 | 0.66 |
| `hybrid` + reranking | 13 of 14 | 19 of 22 | 20 of 22 | 22 of 22 | 0.91 |

Keyword matching helps most when the question names the feature, such as cancellation, elicitation or completions. It can't help when the question shares no distinctive word with the answer. Reranking was measured with `bge-reranker-v2-m3` (Q4_K_M) served by llama.cpp on CPU. It helps most on the SDK docs, where many pages share the same vocabulary and the reranker can tell which one actually answers the question. On the handbook, which is already at 14 of 14, it moves one right answer from first to second place. Both sets are small, so treat these numbers as a direction, not a benchmark. Before 0.9.0, the evaluation asked for 10 passages instead of 20, and reported 18 of 22 and 0.88 with reranking.

#### PDF section names

Since 0.25.0, a PDF page is named after its section when the PDF has bookmarks: `Attention (page 4)` instead of `page 4`. Results and citations show the name, and keyword search matches it. Until 0.29.2 the name was also embedded with the passage; since 0.29.3 only the page number is. On the arXiv papers, with Ollama and `nomic-embed-text`, hybrid search:

| Version | Embedded with the passage | Right page first (hit@1) | Right page in the top 3 | Right page in the top 20 | Mean reciprocal rank |
|---|---|---|---|---|---|
| 0.27.0 | `page 4` | 15 of 28 | 18 of 28 | 28 of 28 | 0.64 |
| 0.27.0 | `Attention (page 4)` | 17 of 28 | 20 of 28 | 28 of 28 | 0.70 |
| 0.28.0 | `page 4` | 19 of 28 | 24 of 28 | 28 of 28 | 0.77 |
| 0.28.0 | `Attention (page 4)` | 18 of 28 | 24 of 28 | 28 of 28 | 0.76 |
| 0.29.3 | `page 4` | 19 of 28 | 24 of 28 | 28 of 28 | 0.77 |

The `page 4` rows for 0.27.0 and 0.28.0 are those versions with the section names taken out. Embedding the name helped while long PDF pages were cut into chunks in the middle of paragraphs: six questions about the two papers with bookmarks ranked their page higher, and none lower. The biggest change was "What label smoothing value was used, and what did it do to perplexity?", whose page went from 20th to 5th once it was named `Regularization (page 8)`.

0.28.0 splits pages between paragraphs, and the gain went away. Leaving out only that change brings it back (17 of 28 right first with names, 15 without), while leaving out only 0.28.0's other change, the word spaces in tightly justified lines, doesn't (19 of 28 either way). On 0.29.2, embedding the name ranked the page higher for 3 questions and lower for 5. A name can also be wrong for a passage: page 19 of the RAG paper is named `G Parameters`, after an appendix that starts on page 18, and the embedded name raised its score for "How many parameters does GPT-3 have?", which the papers don't answer, from 0.59 to 0.64. With 28 questions, the 95% interval is wide (12 to 22 right first), so these numbers show a direction, not a size.

Could names help if they weren't carried too far from where their section starts? On 0.31.2, every question whose page moved when names were embedded asks about a page exactly one page after its section starts: 3 ranked higher and 5 lower. Embedding the name only on the page where its section starts gives the same results as no names, and allowing one page more gives the same results as names everywhere, so no distance limit keeps the gains without the losses.

Markdown files and the other formats still embed their heading: `guide.md > Setup`. Taking it out, on 0.29.3 with the same model, moved one question at most: 12 of the 22 SDK documentation questions were right first either way (mean reciprocal rank 0.66 with headings, 0.67 without), 21 of the 30 real questions with headings and 20 without (0.75 and 0.74), and the handbook stayed at 14 of 14. That's within the noise, so headings stay embedded.

The top 20 are the passages the reranker chooses from by default. Hybrid search has the right page among them for every SDK question, so the three that reranking still gets wrong are the reranker's own choices. For "How do I stop a tool when the user gives up waiting?", hybrid search puts the cancellation page first and the reranker moves it to fourth place. The evaluation warns when a rerank call fails or takes longer than the timeout, because the search then keeps its normal order and reranking looks worse than it is.

**Real questions.** The SDK questions above were written while reading the docs. The real ones weren't, and they behave differently:

| Search mode | Right page first | Right page in the top 3 | Right page in the top 20 | Mean reciprocal rank |
|---|---|---|---|---|
| `vector` | 21 of 30 | 23 of 30 | 26 of 30 | 0.75 |
| `hybrid` | 21 of 30 | 23 of 30 | 27 of 30 | 0.75 |
| `hybrid` + reranking | 23 of 30 | 24 of 30 | 27 of 30 | 0.80 |

Many real questions are short and reuse the docs' own terms, such as "Subscribe to Resources" or "Logging on server", so plain vector search already gets most of them. Reranking adds 2 right answers instead of 7. The 3 questions that no mode finds in the top 20 use words the docs don't: two ask for a "middleware" to count or intercept tool calls, which the docs call filters, and "In-proc MCP server." is what the docs call the in-memory transport. Reranking can only reorder passages that were found, so it can't fix that.

**Aliases.** With the 3-line [alias file](samples/eval/mcp-csharp-sdk-aliases.txt) for the SDK docs (`DOCSRAG_ALIASES=samples/eval/mcp-csharp-sdk-aliases.txt`), hybrid search without reranking finds the right page in the top 20 for all 30 real questions and puts it first for 25 instead of 21. The mean reciprocal rank goes from 0.75 to 0.88. The two "middleware" questions and both in-process questions move to first place. The written SDK questions rank exactly as before. The aliases were written after looking at the questions search missed, so this shows what an alias file does for words you know people use, not how well a list written in advance would guess them. A first version also mapped "load balancer" to stateless mode and "HTTP headers" and "query string" to HttpContext. Those lines didn't help any real question, and on the guard questions they pushed right answers down, one of them out of the top 20. Without them, one guard question moves, from second to third place.

**How sure these numbers are.** With 22 or 30 questions, one question is 3 to 5 points, so the evaluation also resamples the questions 10,000 times (bootstrap) and reports a 95% interval for each mode and for its difference from hybrid search. On the written SDK questions, reranking puts the right page first for 2 to 12 more questions than hybrid search, so its gain is real. On the real questions, the interval for its +2 is -2 to +6, which includes no gain at all: on that set, it may not help. The evaluation also lists the questions that no mode finds in the top 20, which are the ones an alias file can fix. For the real questions, those are the two "middleware" questions and "In-proc MCP server.".

**Context needed.** The evaluation also counts the tokens an assistant reads to reach the right page, using the GPT-4o tokenizer. On the SDK docs, 20 passages are about 3,100 tokens, and the right page is usually the first passage. Without reranking the right page is sometimes much lower, up to 12th place, and reaching it takes 477 tokens on average. With reranking it is never lower than 4th, and it takes 238 tokens on average, half as many. So with reranking, a `topK` of 4 would have been enough for every SDK question. On the real questions it would take 6.

**How many passages to rerank.** On the SDK docs, reranking 10 or 40 passages instead of the default 20 gives exactly the same results: the right page is already in the top 10 for the questions reranking gets wrong, and the reranker still prefers another page. On the real questions, 10 passages also give the same results as 20. With 40, the reranker reaches two of the questions that use different words from the docs: the "middleware" question about counting tool calls moves to 2nd place and "In-proc MCP server." to 5th, so 29 of 30 right pages are in the top 20 instead of 27. But the extra passages also push other right pages down: 22 come first instead of 23, and the mean reciprocal rank stays at 0.80. So the default stays at 20. Reranking 40 passages takes about twice as long as 20.

**Questions with no answer.** `search_docs` always returns the nearest passages, even when the documents don't answer the question. The questions without an answer check whether a score cutoff could tell those cases apart, and it can't. The best passage for "Can I write my MCP server in F#?" scores 0.70, more than the median answerable SDK question (0.64). With hybrid search, a cutoff low enough to keep a result for every answerable question would catch only 1 of the 5 SDK questions without an answer, and 2 of the 6 for the handbook. So `search_docs` has no cutoff, and the assistant that reads the passages decides whether they answer the question.

The gap between the best passage and the best passage from another page did better on the handbook, as long as it had only its three Markdown files: every answerable question had a gap of at least 0.06, and 5 of the 6 questions without an answer stayed below that. Adding `security-policy.pdf` was enough to change that. "Who can I ask the questions I don't want to ask my boss?" still finds "Your buddy" first, but page 1 of the security policy comes within 0.02, and only 3 of the 6 questions without an answer stay below that. On the SDK docs it doesn't help, because many pages cover overlapping topics: the median gap is 0.04 for answerable questions and the same for the others, and none of the questions without an answer stays below every answerable one. A gap cutoff could work for documents with clearly separate topics, but not as a default.

### Measuring your own documents

The evaluation works on any folder. Write a JSON file like the ones in `samples/eval/`, with the folder relative to the path you pass as the second argument:

```json
{
  "source": { "folder": "docs" },
  "questions": [
    { "question": "How do I rotate the API key?", "expected": ["security/keys.md"] },
    { "question": "Can I expense a taxi?", "expected": ["travel.md > Taxis"] }
  ],
  "unanswerable": ["Do we have a gym?"]
}
```

`expected` lists the pages, or `page > heading` sections, that answer each question. A result counts as right if it matches any of them. Then run `dotnet run samples/eval/eval.cs -- my-questions.json /path/to/repository --details`, with the same `DOCSRAG_*` settings the server uses.

What the sets above showed:

- **Collect real questions.** Questions written while reading the documents reuse their words. Real ones, from issues, support tickets or chat, are shorter and sometimes use words the documents never do. On the SDK docs, reranking added 7 right answers on written questions and 2 on real ones.
- **Look at the interval, not just the count.** With 20 to 30 questions, a difference of 2 or 3 is usually inside the 95% interval the evaluation prints.
- **Fix missing words with aliases, not ranking.** The questions the evaluation lists as found by no mode usually ask with other words than the documents. Map those words with [`DOCSRAG_ALIASES`](#aliases), then add guard questions that use the same words in another meaning, and check that they don't drop.
- **Don't rely on a score cutoff.** Add a few questions your documents don't answer. Neither the top score nor the gap to the next page separated them from answerable ones on the SDK docs, so the assistant has to judge.
- **Check that reranking actually ran.** On a slow machine, rerank calls can time out and fall back to the normal order. The evaluation warns about it.

### Project layout

```text
src/DocsRagMcp/
  Program.cs                  host, dependency injection, MCP server setup
  DocsRagOptions.cs           settings and validation
  Tools/DocsTools.cs          the four MCP tools
  Resources/DocsResources.cs  indexed files as MCP resources
  Indexing/DocumentIndexer.cs folder sync: hash, read, chunk, embed, store
  Indexing/PathGuard.cs       allowed-folder checks
  Ingestion/DocumentReader*.cs Markdown, LaTeX, text, HTML, WebVTT/SRT transcripts, Word, Rich Text Format, OpenDocument Text, OpenDocument Presentation, OpenDocument Spreadsheets, EPUB, PowerPoint, Excel, CSV, TSV and PDF reading
  Ingestion/TextChunker.cs    chunking with overlap
  Storage/ChunkStore.cs       SQLite storage, vector and keyword search, rank fusion
  Storage/KeywordQuery.cs     turns a question into a safe FTS5 query
  Reranking/                  optional cross-encoder reranking through a /rerank endpoint
  Embeddings/                 Ollama, OpenAI and Azure OpenAI clients
tests/DocsRagMcp.Tests/       unit and end-to-end tests
samples/                      sample documents, the smoke test and the search evaluation
```

## Roadmap

- An approximate vector index for indexes in the millions of chunks ([#56](https://github.com/Ahmed-Manai/docs-rag-mcp/issues/56))

Contributions are welcome! See [CONTRIBUTING.md](CONTRIBUTING.md) to get started, pick a [good first issue](https://github.com/Ahmed-Manai/docs-rag-mcp/issues?q=is%3Aissue+is%3Aopen+label%3A%22good+first+issue%22), or share an idea in [Discussions](https://github.com/Ahmed-Manai/docs-rag-mcp/discussions).

## Contributors

Thanks to everyone who has contributed:

- [@daocuong11](https://github.com/daocuong11): the `DOCSRAG_RERANK_TIMEOUT` setting (#20) and reStructuredText and AsciiDoc headings (#46)
- [@SACHHH05](https://github.com/SACHHH05): the Jina reranking example (#22)
- [@VInthiranathan](https://github.com/VInthiranathan): the OpenDocument Text reader (#21), its lists and tables (#38), the EPUB reader (#44), the Jupyter notebook reader (#51), the Org mode reader (#62), and PowerPoint tables (#61) and speaker notes (#63)
- [@Christiansada](https://github.com/Christiansada): the PowerPoint reader (#43)
- [@saurabhbhoir456](https://github.com/saurabhbhoir456): `list_sources` by folder (#71), EPUB chapter names from the table of contents (#72), the Excel reader (#83), the Rich Text Format reader (#70), the LaTeX reader (#84), the OpenDocument Presentation reader (#85) and the `index_folder` dry run (#86)
- [@AnkitPorwal04](https://github.com/AnkitPorwal04): EPUB chapter names from the EPUB 2 table of contents (#77), MDX cleanup (#103), PDF section names from bookmarks (#108), a clear message when the evaluation's server doesn't start (#138) and LaTeX passages without citations and layout commands (#139)
- [@Rewaskc02-lang](https://github.com/Rewaskc02-lang): the CSV and TSV reader (#96)
- [@Anilduz](https://github.com/Anilduz): the WebVTT and SRT transcript reader (#97) and the OpenDocument Spreadsheet reader (#104)
- [@sultanofficial717](https://github.com/sultanofficial717): YouTube captions without repeated lines (#102)
- [@EkataRt](https://github.com/EkataRt): no paragraph break in the middle of a sentence where a long paragraph is split (#125)
- [@9jaDevo](https://github.com/9jaDevo): PDF pages named after their section under a repeated running header (#137), underlined Markdown headings (#157), oversized files named in the folder watcher's log (#160), line breaks kept in PowerPoint text (#164) and table rows kept on one line (#170)
- [@Pybsama](https://github.com/Pybsama): naming the files skipped by the 25 MB limit (#153)

## License

[MIT](LICENSE)
