# Regenerate with: vhs assets/demo.tape (needs vhs, Ollama with nomic-embed-text, and dotnet build first)
Output "assets/demo.gif"

Set Shell "bash"
Set FontSize 14
Set Width 1440
Set Height 720
Set Padding 20
Set TypingSpeed 35ms
Set Theme "GitHub Dark"

Hide
Type "export PS1='$ ' && clear"
Enter
Sleep 500ms
Show

Type "# The two MCP calls an assistant makes: index a folder, then search it"
Enter
Sleep 800ms
Type `dotnet run samples/smoke.cs -- "I left my work phone in a taxi. Who do I call?"`
Sleep 500ms
Enter
Wait+Screen@60s /search_docs/
Sleep 7s
