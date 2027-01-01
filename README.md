# NetEvolve.ApiMocks

[![License](https://img.shields.io/github/license/dailydevops/apimocks.svg)](LICENSE)
[![Build Status](https://img.shields.io/github/actions/workflow/status/dailydevops/apimocks/ci.yml?branch=main)](https://github.com/dailydevops/apimocks/actions)
[![Contributors](https://img.shields.io/github/contributors/dailydevops/apimocks.svg)](https://github.com/dailydevops/apimocks/graphs/contributors)

Build a standalone API mock from one or more OpenAPI definitions.

The mock lives in its own project, can be referenced from tests and ships as a very small container. Scenarios are C# code against generated types, so an incompatible spec change breaks the build of the mock instead of a test later on.

> [!IMPORTANT]
> Work in progress. No package has been published on NuGet.org yet ([#28](https://github.com/dailydevops/apimocks/issues/28)), [build them from source](docs/usage.md#getting-the-packages). See [docs/concept.md](docs/concept.md) and the [milestones](https://github.com/dailydevops/apimocks/milestones).

> [!CAUTION]
> Examples of your definitions ship in the image: never use real customer data or credentials. The mock has no
> authentication: never expose it publicly.

## Overview

A source generator reads the definitions at build time and writes routes, types and responses. The runtime serves them on ASP.NET Core, as Native AOT binary in a container or in process in tests.

## Projects

### Libraries

- [**NetEvolve.ApiMocks**](src/NetEvolve.ApiMocks/README.md) - Source generator and MSBuild targets, the package a mock project references
- [**NetEvolve.ApiMocks.Runtime**](src/NetEvolve.ApiMocks.Runtime/README.md) - Routing, validation, scenarios, behaviors and error responses
- [**NetEvolve.ApiMocks.Testing**](src/NetEvolve.ApiMocks.Testing/README.md) - Runs a mock in process in tests
- [**NetEvolve.ApiMocks.Templates**](src/NetEvolve.ApiMocks.Templates/README.md) - `dotnet new apimocks`

### Tests

- **NetEvolve.ApiMocks.Tests.Unit** - Generator and generated code
- **NetEvolve.ApiMocks.Runtime.Tests.Unit** - Runtime
- **NetEvolve.ApiMocks.Testing.Tests.Unit** - Testing support

## Features

- Reads Swagger 2.0 and OpenAPI 3.0, 3.1 and 3.2, as JSON or YAML, from files or URLs
- Answers with the examples of the definition or with generated values
- Checks requests against the definition
- Selects typed scenarios by header or at the start of the instance
- Adds rules for all operations with typed behaviors
- Publishes as a small Native AOT container image

## Getting Started

### Prerequisites

- [.NET SDK 11.0](https://dotnet.microsoft.com/download)
- To publish the container: Linux with `clang` and the zlib development headers

### Installation

1. Clone the repository:

   ```bash
   git clone https://github.com/dailydevops/apimocks.git
   cd apimocks
   ```

2. Build and test:

   ```bash
   dotnet build
   dotnet test
   ```

To create a mock from a local build, see [Getting the packages](docs/usage.md#getting-the-packages).

## Development

### Building

```bash
dotnet build
```

### Running Tests

```bash
# Run all tests
dotnet test

# Run one test project
dotnet test --project tests/NetEvolve.ApiMocks.Tests.Unit
```

### Code Formatting

```bash
csharpier format .
```

### Project Structure

```txt
src/          # Packages
tests/        # Test projects
samples/      # Sample container mock
eng/          # Smoke tests
docs/         # Usage, concept, diagnostics
templates/    # README templates
```

## Contributing

We welcome contributions from the community! Please read our [Contributing Guidelines](CONTRIBUTING.md) before submitting a pull request.

Key points:

- Follow the [Conventional Commits](https://www.conventionalcommits.org/) format for commit messages
- Write tests for new functionality
- Follow existing code style and conventions
- Update documentation as needed

## Code of Conduct

This project adheres to the Contributor Covenant [Code of Conduct](CODE_OF_CONDUCT.md). By participating, you are expected to uphold this code. Please report unacceptable behavior to [info@daily-devops.net](mailto:info@daily-devops.net).

## Documentation

- **[Usage](docs/usage.md)** - Template, definitions, scenarios, behaviors, tests, container
- **[Concept](docs/concept.md)** - Goals and design decisions
- **[Diagnostics](docs/diagnostics.md)** - All diagnostic IDs
- **[Contributing Guidelines](CONTRIBUTING.md)** - How to contribute to this project
- **[License](LICENSE)** - Project licensing information

## Versioning

This project uses [GitVersion](https://gitversion.net/) for automated semantic versioning based on Git history and [Conventional Commits](https://www.conventionalcommits.org/).

## Support

- **Issues**: Report bugs or request features on [GitHub Issues](https://github.com/dailydevops/apimocks/issues)
- **Documentation**: Read the full documentation in this repository

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.

---

> [!NOTE]
> **Made with ❤️ by the NetEvolve Team**
> Visit us at [https://daily-devops.net](https://daily-devops.net) for more information about our services and solutions.
