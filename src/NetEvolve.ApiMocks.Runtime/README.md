# NetEvolve.ApiMocks.Runtime

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.ApiMocks.Runtime.svg)](https://www.nuget.org/packages/NetEvolve.ApiMocks.Runtime/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.ApiMocks.Runtime.svg)](https://www.nuget.org/packages/NetEvolve.ApiMocks.Runtime/)
[![License](https://img.shields.io/github/license/dailydevops/apimocks.svg)](https://github.com/dailydevops/apimocks/blob/main/LICENSE)

Runtime of the mocks which [NetEvolve.ApiMocks](https://www.nuget.org/packages/NetEvolve.ApiMocks/) generates. It is a dependency of that package, a mock project does not reference it directly.

## Features

- Serves the generated routes on ASP.NET Core, over HTTP or HTTPS
- Checks parameters and JSON bodies against the definition
- Selects scenarios by header or at the start of the instance
- Applies behaviors to all matching operations
- Supports Native AOT

## Installation

Not published on NuGet.org yet, [build the packages from source](https://github.com/dailydevops/apimocks/blob/main/docs/usage.md#getting-the-packages).

```bash
dotnet add package NetEvolve.ApiMocks.Runtime
```

```xml
<PackageReference Include="NetEvolve.ApiMocks.Runtime" Version="x.x.x" />
```

## Quick Start

The generated code uses it, there is nothing to set up.

## Usage

### Basic Example

```csharp
namespace Shop.Mock;

using NetEvolve.ApiMocks.Runtime;
using Shop.Mock.Orders;

[MockScenario("order-not-found")]
public sealed class OrderNotFound : IOrdersScenario
{
    public void Configure(OrdersScenarioBuilder mock) =>
        mock.GetOrder.When(r => r.Id == "4711").Respond404(new Problem { Title = "Order not found" });
}
```

### Advanced Example

```csharp
namespace Shop.Mock;

using System;
using NetEvolve.ApiMocks.Runtime;

public sealed class PositiveIds : IMockBehavior
{
    public void Configure(MockBehaviorBuilder mock) =>
        mock.Parameters<long>(p => p.Name.EndsWith("id", StringComparison.OrdinalIgnoreCase))
            .RejectWhen(id => id < 1, "must be 1 or greater");
}
```

## Requirements

- .NET 11 with ASP.NET Core

## Related Packages

- [**NetEvolve.ApiMocks**](https://www.nuget.org/packages/NetEvolve.ApiMocks/) - Source generator and MSBuild targets
- [**NetEvolve.ApiMocks.Testing**](https://www.nuget.org/packages/NetEvolve.ApiMocks.Testing/) - Runs a mock in process in tests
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
