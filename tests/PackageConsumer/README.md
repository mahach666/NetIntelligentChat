# Package consumers

Three tiny projects that use the packages the way a stranger would: they restore `NetIntelligentChat.Wpf` (and, through it, `NetIntelligentChat.Core`),
`NetIntelligentChat.Sources` or `NetIntelligentChat.Contracts` from a folder with freshly packed `.nupkg` files and build. `ContractsConsumer` is also run:
it plays the chat and sends every request of the protocol to a module. CI runs them after `dotnet pack`;
they are not part of the solution because they need the packages to exist first.

```powershell
dotnet pack src/NetIntelligentChat.Core  -c Release -o artifacts
dotnet pack src/NetIntelligentChat.Wpf   -c Release -o artifacts
dotnet pack src/NetIntelligentChat.Sources -c Release -o artifacts
dotnet pack src/NetIntelligentChat.Contracts -c Release -o artifacts
dotnet build tests/PackageConsumer/BinaryConsumer  -c Release -p:PackageFeed=$PWD/artifacts
dotnet build tests/PackageConsumer/SourcesConsumer -c Release -p:PackageFeed=$PWD/artifacts
dotnet run --project tests/PackageConsumer/ContractsConsumer -c Release -p:PackageFeed=$PWD/artifacts
```
