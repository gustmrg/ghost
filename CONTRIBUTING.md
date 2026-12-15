# Contributing to Ghost

## Commit Convention

This project uses Conventional Commits with a mandatory scope:

```text
type(scope): short description
```

Where:
- `type` is one of: `feat`, `fix`, `docs`, `refactor`, `test`, `chore`, `build`, `ci`, `perf`, `style`, `revert`
- `scope` is the area affected:
  - `server`: C# code in `src/Ghost`
  - `web`: `src/Ghost/wwwroot`
  - `deploy`: Dockerfile, `deploy/`, workflows
  - combine with a comma when needed, e.g. `server,web`

### Examples

```text
feat(web): show when the other person is typing
fix(server): drop pending messages when a participant leaves
ci(deploy): pin build-push-action to v7.4.0
```

## Pull Request Guidelines

- Keep PRs focused and small when possible.
- Describe user-visible behavior changes.
- Include notes on what you ran and whether it passed.
- Update the README when behavior or setup changes.

## Local Checks

```bash
cd src/Ghost
dotnet build -c Release   # also runs the trimming/AOT analyzers
docker build -t ghost:local .
```

## Branching

Use descriptive branch names, for example `feat/typing-indicator` or `fix/reconnect-loop`.
