# NetEvolve.Understudy

Build a standalone API mock from one or more OpenAPI definitions.

The mock lives in its own project, can be referenced from tests and ships as a very small container. Scenarios are C# code against generated types, so an incompatible spec change breaks the build of the mock instead of a test later on.

> [!IMPORTANT]
> Work in progress. No package has been published on NuGet.org yet ([#28](https://github.com/dailydevops/understudy/issues/28)), [build them from source](docs/usage.md#getting-the-packages). See [docs/concept.md](docs/concept.md) and the [milestones](https://github.com/dailydevops/understudy/milestones).

> [!CAUTION]
> Examples of your definitions ship in the image: never use real customer data or credentials. The mock has no
> authentication: never expose it publicly.

## Documentation

- [Usage](docs/usage.md): template, definitions, scenarios, behaviors, tests, container
- [Concept](docs/concept.md)
- [Diagnostics](docs/diagnostics.md)

## Requirements

.NET 11 SDK. Publishing the container needs Linux with `clang`, see [Container](docs/usage.md#container).
