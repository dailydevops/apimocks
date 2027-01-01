# NetEvolve.ApiMocks

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.ApiMocks.svg)](https://www.nuget.org/packages/NetEvolve.ApiMocks/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.ApiMocks.svg)](https://www.nuget.org/packages/NetEvolve.ApiMocks/)
[![License](https://img.shields.io/github/license/dailydevops/apimocks.svg)](https://github.com/dailydevops/apimocks/blob/main/LICENSE)

Source generator which turns OpenAPI definitions into an API mock at build time.

## Features

- Reads Swagger 2.0 and OpenAPI 3.0, 3.1 and 3.2, as JSON or YAML
- Generates routes, types, request checks and responses
- Generates typed builders for scenarios and behaviors
- Loads definitions by URL with a checked-in copy
- Reports what it does not support as diagnostics

## Installation

Not published on NuGet.org yet, [build the packages from source](https://github.com/dailydevops/apimocks/blob/main/docs/usage.md#getting-the-packages).

```bash
dotnet add package NetEvolve.ApiMocks
```

```xml
<PackageReference Include="NetEvolve.ApiMocks" Version="x.x.x" />
```

## Quick Start

```xml
<ItemGroup>
  <ApiMocksSpec Include="orders.yaml" Name="Orders" />
</ItemGroup>
```

> [!CAUTION]
> Examples of your definitions ship in the image: never use real customer data or credentials. The mock has no
> authentication: never expose it publicly.

## Usage

### Basic Example

A scenario:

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

A behavior which applies to all operations:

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

- .NET 11 SDK
- To publish the container: Linux with `clang` and the zlib development headers

## Related Packages

- [**NetEvolve.ApiMocks.Runtime**](https://www.nuget.org/packages/NetEvolve.ApiMocks.Runtime/) - Runtime of the generated mocks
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
