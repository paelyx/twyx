<p align="center">
  <img src="./assets/readme-banner.svg" width="640" alt="Twyx — A Paelyx Project. Dual-pane terminal file manager." />
</p>

Twyx is a dual-pane terminal file manager for Windows inspired by Total Commander.

File operations will run in the background, keeping both panes usable. A side status bar will show copy progress.

## Architecture

Run Twyx with `./run.ps1` from PowerShell 7. The executable remains in [Host](src/Paelyx.Twyx.Host/Program.cs), which connects the following projects.

- [Application](src/Paelyx.Twyx.Application) owns navigation, pane state, and the contracts for external operations.
- [FileSystem](src/Paelyx.Twyx.FileSystem) reads directories and translates file system failures into application errors.
- [Terminal](src/Paelyx.Twyx.Terminal) maps keyboard input to commands and renders both panes with Terminal.Gui.

Both adapters depend on Application. Application has no project or package dependencies.

## Tests

Run all tests with `dotnet test Paelyx.Twyx.slnx -c Release`. [CI](.github/workflows/ci.yml) runs the two projects in parallel. To run either suite locally, use the corresponding command.

| Suite | Command |
| --- | --- |
| Unit | `dotnet test tests/Paelyx.Twyx.Host.Tests -c Release` |
| Integration | `dotnet test tests/Paelyx.Twyx.IntegrationTests -c Release` |

After both suites pass, the GitHub Actions run summary shows combined coverage. Download the `test-coverage` artifact for the Cobertura XML report.

## Benchmarks

The [navigation latency benchmark](benchmarks/latency/README.md) compares Twyx with Yazi in WezTerm on Windows. Use `--baseline` to include an earlier Twyx build in the same run.

## Linking pull requests to issues

For issue #42, use a branch such as `feature/42-navigation` or `fix/42-input`.
When you open, reopen, or retarget a pull request to `main` from this repository, GitHub Actions appends `Closes #42` to the description if the issue is open and the PR has no closing links.
GitHub closes the issue when the PR merges. For partial work, remove the closing line before merging.

## Optional Git hook

Run `git config --local core.hooksPath .githooks` to enable the commit message hook in this clone.
On a branch such as `infra/1-ci-init`, it prefixes the subject with `[1]` and leaves existing issue prefixes and Git autosquash markers intact.
