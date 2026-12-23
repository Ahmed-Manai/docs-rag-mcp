# Real files

The other reader tests build small documents by hand, so they check what their author thought of. These files were written by real programs instead, so the tests in `RealFileTests.cs` notice when a reader misses something those programs write. That's how they found that HTML tables put a cell's paragraph on a line of its own.

| File | Written by |
|---|---|
| `travel-policy.html` | Hand-written, the source of the Writer files |
| `travel-policy.docx`, `.odt`, `.pdf`, `.epub` | LibreOffice Writer, from `travel-policy.html` |
| `launch-plan.pptx` | LibreOffice Impress, from a deck made with python-pptx |
| `price-list.xlsx` | LibreOffice Calc, from a workbook made with openpyxl, with a hidden sheet |
| `contacts.csv` | Python standard library CSV writer, with a quoted multiline field and a trailing empty cell |

To make them again (the tests compare text, so a newer LibreOffice may need the expected text updated):

```bash
sudo apt-get install --no-install-recommends libreoffice-writer libreoffice-impress libreoffice-calc
pip install python-pptx openpyxl
python3 tests/DocsRagMcp.Tests/Fixtures/source/make-sources.py   # writes /tmp/fx/src
cd /tmp/fx/src
soffice --headless --writer --convert-to docx:"MS Word 2007 XML" --outdir ../out travel-policy.html
soffice --headless --writer --convert-to odt --outdir ../out travel-policy.html
soffice --headless --writer --convert-to pdf:writer_pdf_Export --outdir ../out travel-policy.html
soffice --headless --writer --convert-to epub --outdir ../out travel-policy.html
soffice --headless --convert-to pptx:"Impress MS PowerPoint 2007 XML" --outdir ../out launch-plan.pptx
soffice --headless --convert-to xlsx:"Calc MS Excel 2007 XML" --outdir ../out price-list.xlsx
```

When you add a reader, add a file written by a real program here, and a test for it.
