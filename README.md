# NetEvolve.Understudy

Build a standalone API mock from one or more OpenAPI definitions.

The mock lives in its own project, can be referenced from tests and ships as a very small container. Scenarios are C# code against generated types, so an incompatible spec change breaks the build of the mock instead of a test later on.

> [!IMPORTANT]
> Work in progress. No package has been published yet. See [docs/concept.md](docs/concept.md) and the [milestones](https://github.com/dailydevops/understudy/milestones).

## Documentation

- [Diagnostics](docs/diagnostics.md)

## Requirements

.NET 11 SDK.
