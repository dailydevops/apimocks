# NetEvolve.ApiMocks.Templates

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.ApiMocks.Templates.svg)](https://www.nuget.org/packages/NetEvolve.ApiMocks.Templates/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.ApiMocks.Templates.svg)](https://www.nuget.org/packages/NetEvolve.ApiMocks.Templates/)
[![License](https://img.shields.io/github/license/dailydevops/apimocks.svg)](https://github.com/dailydevops/apimocks/blob/main/LICENSE)

`dotnet new` template for a container mock built from OpenAPI definitions.

## Features

- Creates a mock project with a definition and a scenario
- Sets up Native AOT and a small container image
- Serves HTTPS only

## Installation

Not published on NuGet.org yet, [build the packages from source](https://github.com/dailydevops/apimocks/blob/main/docs/usage.md#getting-the-packages).

```bash
dotnet new install NetEvolve.ApiMocks.Templates
```

## Quick Start

```bash
dotnet new apimocks -n Shop.Mock
cd Shop.Mock
dotnet build
```

## Usage

See [Create a mock](https://github.com/dailydevops/apimocks/blob/main/docs/usage.md#create-a-mock) and [Container](https://github.com/dailydevops/apimocks/blob/main/docs/usage.md#container).

## Requirements

- .NET 11 SDK
- To publish the container: Linux with `clang` and the zlib development headers

## Related Packages

- [**NetEvolve.ApiMocks**](https://www.nuget.org/packages/NetEvolve.ApiMocks/) - Source generator and MSBuild targets
- [**NetEvolve.ApiMocks.Runtime**](https://www.nuget.org/packages/NetEvolve.ApiMocks.Runtime/) - Runtime of the generated mocks
- [**NetEvolve.ApiMocks.Testing**](https://www.nuget.org/packages/NetEvolve.ApiMocks.Testing/) - Runs a mock in process in tests

## Documentation

For complete documentation, please visit the [official documentation](https://github.com/dailydevops/apimocks/blob/main/docs/usage.md).

## Contributing

Contributions are welcome! Please read the [Contributing Guidelines](https://github.com/dailydevops/apimocks/blob/main/CONTRIBUTING.md) before submitting a pull request.

## Support

- **Issues**: Report bugs or request features on [GitHub Issues](https://github.com/dailydevops/apimocks/issues)
- **Documentation**: Read the full documentation at [https://github.com/dailydevops/apimocks](https://github.com/dailydevops/apimocks)

## License

This project is licensed under the MIT License - see the [LICENSE](https://github.com/dailydevops/apimocks/blob/main/LICENSE) file for details.

---

> [!NOTE]
> **Made with ❤️ by the NetEvolve Team**
> Visit us at [https://daily-devops.net](https://daily-devops.net) for more information about our services and solutions.
