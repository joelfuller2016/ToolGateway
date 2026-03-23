# TASK-004: Add request.Args validation in OpenCliService

## Status: COMPLETE

## Changes
Added defense-in-depth validation for `request.Args` in `RunCommandAsync()`:

1. Added `SafeArgRegex()` source-generated regex that allows: alphanumeric, hyphens, underscores, dots, slashes, colons, equals, spaces, at-signs, commas, plus, asterisk, question mark, hash, brackets.

2. Added `ValidateArgs()` static method that checks each arg against the regex and returns the first invalid arg (or null if all pass).

3. Added validation call at the top of `RunCommandAsync()` before building CLI args. Invalid args return an error `RunCommandResult` immediately.

## Files Modified
- `src/ToolGateway.Plugins.OpenCli/OpenCliService.cs` — added SafeArgRegex, ValidateArgs method, and validation in RunCommandAsync

## Verification
- Args containing shell metacharacters (`|`, `;`, `&`, `$`, backtick, `\n`, `\r`) are rejected
- Normal args like file paths (`/usr/bin/foo`), URLs (`http://example.com`), and flags (`--verbose=true`) pass validation
- Empty args are allowed (skipped in validation)
