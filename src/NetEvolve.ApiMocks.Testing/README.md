# NetEvolve.ApiMocks.Testing

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.ApiMocks.Testing.svg)](https://www.nuget.org/packages/NetEvolve.ApiMocks.Testing/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.ApiMocks.Testing.svg)](https://www.nuget.org/packages/NetEvolve.ApiMocks.Testing/)
[![License](https://img.shields.io/github/license/dailydevops/apimocks.svg)](https://github.com/dailydevops/apimocks/blob/main/LICENSE)

Runs a mock built with NetEvolve.ApiMocks in process in tests, without network.

## Features

- Starts one definition on the ASP.NET Core test server
- Creates an `HttpClient` for it
- Selects a scenario at the start
- Ignores settings files and environment variables of the test run

## Installation

Not published on NuGet.org yet, [build the packages from source](https://github.com/dailydevops/apimocks/blob/main/docs/usage.md#getting-the-packages).

```bash
dotnet add package NetEvolve.ApiMocks.Testing
```

```xml
<PackageReference Include="NetEvolve.ApiMocks.Testing" Version="x.x.x" />
```

## Quick Start

Reference the mock project, here with [TUnit](https://tunit.dev):

```csharp
using NetEvolve.ApiMocks.Testing;
using Shop.Mock.Orders;

public class OrderTests
{
    [Test]
    public async Task Missing_order_returns_404()
    {
        await using var mock = await MockHost.StartAsync<OrdersMock>(scenario: "order-not-found");
        using var client = mock.CreateClient();

        using var response = await client.GetAsync("/orders/4711");

        await Assert.That((int)response.StatusCode).IsEqualTo(404);
    }
}
```

## Usage

See [Tests](https://github.com/dailydevops/apimocks/blob/main/docs/usage.md#tests).

## Requirements

- .NET 11

## Related Packages

- [**NetEvolve.ApiMocks**](https://www.nuget.org/packages/NetEvolve.ApiMocks/) - Source generator and MSBuild targets
- [**NetEvolve.ApiMocks.Runtime**](https://www.nuget.org/packages/NetEvolve.ApiMocks.Runtime/) - Runtime of the generated mocks
- [**NetEvolve.ApiMocks.Templates**](https://www.nuget.org/packages/NetEvolve.ApiMocks.Templates/) - `dotnet new` template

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
