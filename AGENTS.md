# AGENTS.md

## win-optimizer

- Use the [development guide](docs/DEVELOPMENT.md) for Windows setup, build, and packaging commands.
- Reuse `build/` and its incremental outputs for application builds. For an isolated build, use a stable path under `build/`, such as `build/isolated/`. Preserve the runnable build and reusable intermediates when you clean up.
- Keep tests in `tests/`. Use the [test guide](tests/README.md) to select the suite or native UI host for the change.
