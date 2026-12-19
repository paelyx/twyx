<p align="center">
  <img src="./assets/readme-banner.svg" width="640" alt="Twyx — A Paelyx Project. Dual-pane terminal file manager." />
</p>

Twyx is a dual-pane terminal file manager for Windows inspired by Total Commander.

File operations will run in the background, keeping both panes usable. A side status bar will show copy progress.

## Tests

Run all tests with `dotnet test Paelyx.Twyx.slnx -c Release`. [CI](.github/workflows/ci.yml) runs the two projects in parallel. To run either suite locally, use the corresponding command.

| Suite | Command |
| --- | --- |
| Unit | `dotnet test tests/Paelyx.Twyx.Host.Tests -c Release` |
| Integration | `dotnet test tests/Paelyx.Twyx.IntegrationTests -c Release` |

After both suites pass, the GitHub Actions run summary shows combined coverage. Download the `test-coverage` artifact for the Cobertura XML report.

## Optional Git hook

Run `git config --local core.hooksPath .githooks` to enable the commit message hook in this clone.
On a branch such as `infra/1-ci-init`, it prefixes the subject with `[1]` and leaves existing issue prefixes and Git autosquash markers intact.
