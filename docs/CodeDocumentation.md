# C# documentation conventions

Apply these conventions to all new code and keep the documentation consistent whenever existing code changes.

All handwritten type, method, constructor and delegate declarations have an English XML summary, including private/nested declarations and test helpers. Explain purpose, ownership and externally relevant effects rather than expanding the identifier into a sentence.

Leave one blank line before each XML summary. Use remarks for details such as retry identity, source sequence allocation, ingestion versus physical recording completion, callback thread ownership and live versus durable delivery. Preserve useful inline explanations of nonobvious algorithms.

Document public configuration/contract properties when units, defaults, credentials, timing or lifetime would otherwise be unclear. Local functions and lambdas are documented with surrounding or inline explanations when necessary; they are not separate XML-documentation targets. Do not add generated filler comments to trivial accessors.

Generated compiler outputs and Entity Framework designer/model snapshots are excluded from manual coverage. Their source declarations and hand-maintained migrations remain included.

Run the existing documentation check from the solution directory:

~~~text
dotnet run --project tests/RecordingManager.DocumentationChecks
~~~

The project retains its legacy name but checks the entire solution. It validates summary coverage, nonempty summaries, XML syntax and the blank line before each summary. English wording and factual accuracy require editorial review; the check does not invent generic descriptions.
