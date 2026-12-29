# Contributing to docs-rag-mcp

Thanks for your interest in docs-rag-mcp! Bug reports, ideas, documentation fixes and code are all welcome.

## Where to start

- Issues labelled [good first issue](https://github.com/Ahmed-Manai/docs-rag-mcp/issues?q=is%3Aissue+is%3Aopen+label%3A%22good+first+issue%22) are small and come with pointers to the code involved.
- Have a question or an idea that isn't a bug yet? Start a thread in [Discussions](https://github.com/Ahmed-Manai/docs-rag-mcp/discussions).
- Before you start on something bigger, comment on the issue (or open one) so we can agree on the approach first.

## Set up

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Nothing else is required to build and run the tests.

```bash
git clone https://github.com/Ahmed-Manai/docs-rag-mcp.git
cd docs-rag-mcp
dotnet build
dotnet test
```

The tests use a deterministic fake embedding model and a fake reranker, so they need no network and no API key. A few of them start the real server process and talk to it over MCP.

To check a change against a real model, install [Ollama](https://ollama.com), run `ollama pull nomic-embed-text`, and then:

```bash
dotnet run samples/smoke.cs -- "How much can I spend on a hotel in Paris?"
```

You can also open the repository in GitHub Codespaces and work entirely in the browser.

## Making a change

1. Fork the repository and create a branch from `main`.
2. Keep the change focused on one thing. Small pull requests are reviewed faster.
3. Add or update tests for the behaviour you changed. Test files live in `tests/DocsRagMcp.Tests`, next to the area they cover.
4. Make sure `dotnet build` and `dotnet test` pass. Warnings are treated as errors, and the code style in `.editorconfig` is checked during the build. Run `dotnet format` before you commit: CI checks the formatting with `dotnet format --verify-no-changes`.
5. If users will notice the change, add a line under a new `## Unreleased` heading in `CHANGELOG.md`.
   If you change how a format that is already supported is read, so that its files would give different passages, raise that format's number in `ReaderVersions` in `src/DocsRagMcp/Ingestion/DocumentReader.cs`. Files of that format that are already indexed are then read again after the upgrade.
6. Open a pull request and fill in the template. CI builds and tests it on Linux, Windows and macOS.

When a pull request changes `src/`, a second check, **Search quality**, runs the search evaluation in `samples/eval` with real embeddings from Ollama. It fails if hybrid search finds the right page for fewer questions than it does on `main`, less one, or if more than one question it got right is no longer right, even when others are right instead. The job summary names every question that moved. The tests use a fake embedding model, so this is the check that notices when a change to reading, chunking or ranking makes answers harder to find. The job summary shows the results. The slower set of real questions runs once a week instead, so it won't hold up your pull request. To see each question's rank on your machine, start Ollama, run `ollama pull nomic-embed-text`, and then:

```bash
dotnet build
dotnet run samples/eval/eval.cs -- samples/eval/handbook.json . --details
```

If your change improves search, you can raise the minimums in `.github/workflows/search-quality.yml`. If it moves questions on purpose, update the set's baseline by adding `--write-baseline samples/eval/handbook.baseline.json` (or the file for the set you ran), and say in the pull request which questions moved and why.

## Testing a reader on real files

Tests check what you expect a file to look like, and real files often look different. Every reader merged so far had a gap that only showed up on a file someone else wrote: TextEdit's line breaks in RTF, text in grouped shapes in Impress, a sentence on the same line as a LaTeX heading. Before you open a pull request that changes a reader, run it on a few real files:

```bash
dotnet run samples/read.cs -- path/to/file.rtf path/to/folder
```

It prints the parts each file is split into, what each part is named and its text, and needs no embedding model. Read the output, not just the number of parts: look for text that is missing, repeated, run together or full of markup.

Where to find real files:

- **Files written by the tools people use.** LibreOffice converts between most formats from the command line, for example `soffice --headless --convert-to rtf travel-policy.docx`. If you have Word, Google Docs or a macOS app, try their files too: each writer has its own habits.
- **Other projects' test files.** Apache POI keeps hundreds of real Office files from its bug reports in [`test-data`](https://github.com/apache/poi/tree/trunk/test-data), and the Python package webvtt-py ships sample subtitles.
- **Public documents.** arXiv serves both the PDF and the LaTeX source of each paper (`https://arxiv.org/e-print/1706.03762`), and many documentation sites are on GitHub as Markdown or MDX.
- **GitHub code search** finds files by extension, for example `extension:rtf`. Files kept in Git LFS download from `media.githubusercontent.com` instead of `raw.githubusercontent.com`.

Say in the pull request which files you tried. Don't commit files you didn't write unless their license allows it: when a real file shows a problem, a small file you write yourself with the same structure makes the better test.

## When main moves on

Other pull requests may be merged while yours is open, and a release changes `CHANGELOG.md` and the version, so your branch can end up in conflict with `main`. That's expected and not your fault.

- **Merge or rebase, whichever you prefer.** Pull requests are squash-merged, so your branch's history doesn't matter: `main` gets one commit, with you as its author. Force-pushing a rebased branch is fine too.
- **Keep what's on `main`.** When `main` added a line next to yours, such as a file extension in `SupportedExtensions` or a format in the README, keep both.
- **Changelog:** if a release turned `## Unreleased` into a version heading, add a new `## Unreleased` heading above it and move your line there.

If a conflict isn't clear, say so in the pull request. I'll tell you which lines to keep, or fix it in the review.

## Credit

When your pull request is merged, the commit on `main` is yours. The release that ships it names you in `CHANGELOG.md`, and the README's Contributors list says what you built.

## Project layout

| Path | What's there |
|------|--------------|
| `src/DocsRagMcp/Tools/` | The MCP tools (`index_folder`, `search_docs`, `list_sources`, `remove_from_index`) |
| `src/DocsRagMcp/Resources/` | The indexed files as MCP resources |
| `src/DocsRagMcp/Ingestion/` | Reading each file format (one `DocumentReader.*.cs` file per format), and chunking |
| `tests/DocsRagMcp.Tests/Fixtures/` | Files written by real programs, read by `RealFileTests.cs`. When you add a reader, add one here too (see its README) |
| `src/DocsRagMcp/Indexing/` | Folder sync and the allowed-folder checks |
| `src/DocsRagMcp/Storage/` | SQLite storage and vector search |
| `src/DocsRagMcp/Embeddings/` | Ollama, OpenAI and Azure OpenAI clients |
| `src/DocsRagMcp/Reranking/` | Optional reranking of the best results through a `/rerank` endpoint |

## After your pull request is merged

Every change that users will notice is credited in the [CHANGELOG](CHANGELOG.md) with your GitHub name, and you're added to the Contributors list in the [README](README.md#contributors) with the next release, which goes out to [NuGet](https://www.nuget.org/packages/DocsRagMcp) and the MCP registry.

If docs-rag-mcp is useful to you, a star on the repository helps other people find it.

## Reporting security issues

Please don't open a public issue for a security problem. Use [private vulnerability reporting](https://github.com/Ahmed-Manai/docs-rag-mcp/security/advisories/new) instead.

## License

By contributing, you agree that your contributions are licensed under the [MIT License](LICENSE).
