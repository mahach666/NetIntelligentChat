# Contributing

Thank you for wanting to help. By taking part you agree to be respectful to everyone in the project.

## Before you start

- Found a bug or have an idea? Search the [issues](https://github.com/mahach666/NetIntelligentChat/issues) first, it may already be there.
- Do not report vulnerabilities in public issues; follow [SECURITY.md](SECURITY.md).
- Questions about using the chat: read the [documentation](docs/index.md) first, then open an issue.

## Reporting a bug

Open an issue with the "Bug report" template and tell us: the version of the package, the host application and its version, the .NET target (`net48`, `net8.0-windows`), the steps to reproduce, the expected and the actual result, and the log lines without keys, passwords or customer data. The log is in `%LocalAppData%\<ProductId>\logs`; it has events only, no conversation texts.

## Suggesting an improvement

Open an issue with the "Feature request" template. Describe the problem you want to solve, not only the solution you have in mind. For a big change, talk it through in an issue before you write the code.

## Pull requests

1. Fork the repository and branch from the default branch.
2. Build and test as described in [docs/development.md](docs/development.md):
   ```powershell
   dotnet build NetIntelligentChat.sln -c Release -warnaserror
   dotnet test tests/NetIntelligentChat.Core.Tests -c Release
   ```
3. Keep the change small and on topic. Do not mix it with formatting or refactoring of unrelated code.
4. Add or update tests for a change of behaviour.
5. User-visible text goes through `Loc.T/F/K` in English, and every language table gets its translation (the guard tests tell you what is missing; see [docs/localization.md](docs/localization.md)). English is the language of the repository: code, comments and commit messages.
6. Add a line to **Unreleased** in [CHANGELOG.md](CHANGELOG.md).
7. Open the pull request and fill in the template: what changed, why, how it was checked.

A pull request that does not build or does not pass the tests will not be merged. The maintainer may ask for changes.

## License of a contribution

The project is distributed under the [Apache License 2.0](LICENSE). By sending a pull request you confirm that you have the right to contribute the code and agree that it is distributed under that license.
