## Why

The application has grown beyond the original single-window shape: `MainForm.cs`, `MainForm.Designer.cs`, and `ReleaseServices.cs` now mix UI, release workflow, configuration, remote operations, and log extraction concerns. This makes small changes hard to review and raises the risk of touching unrelated behavior while fixing layout or release issues.

## What Changes

- Reorganize C# source files into a small set of purpose-based directories without changing runtime behavior.
- Keep the log extraction implementation intentionally compact because it is a focused feature and most of its helper types are used only inside that capability.
- Separate release workflow code from UI code so build, generate, deploy, version update, and command execution are easier to navigate.
- Move configuration model/loading code into a dedicated source directory while preserving the existing `Config/` runtime configuration directory.
- Keep WinForms partial files together under `UI/` and avoid over-splitting tab-specific layout files in this change.
- Preserve existing namespace, public behavior, config files, published output shape, and tests.

## Capabilities

### New Capabilities
- `project-structure`: Defines the intended source directory organization and behavioral preservation requirements for project reorganization.

### Modified Capabilities

None. Existing `log-extraction` behavior is not intended to change.

## Impact

- Affected code: `MainForm.cs`, `MainForm.Designer.cs`, `MainForm.resx`, `ReplaceFileSelectionForm.cs`, `ReleaseServices.cs`, `ReleaseConfig.cs`, `LogExtractionServices.cs`, and project metadata if needed.
- Affected tests: existing log extraction tests must continue to pass.
- Build and publish commands must continue to work with the reorganized source files.
- No new runtime dependency, configuration key, user-facing workflow, or UI layout change is intended.
