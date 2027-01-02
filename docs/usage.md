# Using ApiMocks

ApiMocks turns one or more OpenAPI definitions into a standalone API mock at build time.

> [!CAUTION]
> **No real data and no credentials in definitions.** Examples, `default`, `const` and `enum` values of a definition, and
> everything your scenarios return, are compiled into the mock and ship in the container image. Anyone who can pull the
> image can read them. Use synthetic data only, never real customer data, passwords, API keys or tokens. Check
> definitions which you did not write, such as exports of a production API, before you use them.

> [!CAUTION]
> **The mock has no authentication. Do not expose it publicly.** `security` in a definition is not evaluated
> ([NAM0004](diagnostics.md#nam0004)): every caller gets an answer, can list the scenarios and can switch them with a
> header. Run it on your machine, in CI or in a private network only.

## Requirements

- .NET 11 SDK
- To publish the container: Linux with `clang` and the zlib development headers (on Ubuntu
  `apt-get install clang zlib1g-dev`), see [Container](#container)

## Getting the packages

> [!IMPORTANT]
> No package is published on NuGet.org yet ([#28](https://github.com/dailydevops/apimocks/issues/28)). Until then,
> pack them from a clone of this repository into a local folder.

From the root of the clone:

```bash
for project in NetEvolve.ApiMocks NetEvolve.ApiMocks.Runtime NetEvolve.ApiMocks.Testing NetEvolve.ApiMocks.Templates; do
  dotnet pack "src/$project" -c Release -o "$HOME/apimocks-feed" -p:IsPackable=true -p:Version=0.0.0-local
done
dotnet new install "$HOME/apimocks-feed/NetEvolve.ApiMocks.Templates.0.0.0-local.nupkg"
```

## Create a mock

In a folder outside of the clone:

```bash
dotnet new apimocks -n Shop.Mock
cd Shop.Mock
dotnet new nugetconfig
dotnet nuget add source "$HOME/apimocks-feed" --name apimocks-local --configfile nuget.config
dotnet build
```

The project contains `orders.yaml`, a scenario in `OrderNotFound.cs` and these settings:

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <MockHosting>Container</MockHosting>
    <!-- HTTPS only. Set to false for HTTP, for example without a certificate. -->
    <MockHttps>true</MockHttps>

    <PublishAot>true</PublishAot>
    <InvariantGlobalization>true</InvariantGlobalization>
    <!-- Smaller image: no server GC, no event pipe (dotnet-trace and dotnet-counters), code optimized for size. -->
    <ServerGarbageCollection>false</ServerGarbageCollection>
    <EventSourceSupport>false</EventSourceSupport>
    <OptimizationPreference>Size</OptimizationPreference>
    <ContainerFamily>resolute-chiseled</ContainerFamily>
    <ContainerRepository>mocks/shop-mock</ContainerRepository>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NetEvolve.ApiMocks" Version="0.0.0-local" />
    <!-- Examples of the definitions are shipped in the image, use synthetic data only. -->
    <ApiMocksSpec Include="orders.yaml" Name="Orders" />
  </ItemGroup>
</Project>
```

The template serves HTTPS only and needs a certificate. Create the ASP.NET Core development certificate once, and export
its public part for clients which do not use the certificate store of your system:

```bash
dotnet dev-certs https
mkdir -p "$HOME/.aspnet/https"
dotnet dev-certs https -ep "$HOME/.aspnet/https/mock.pem" --format PEM
```

Start the mock with `dotnet run`. It listens on `localhost`, port 8080. With `MockHosting` `Container` it listens on **all**
network interfaces when it runs in a container (`DOTNET_RUNNING_IN_CONTAINER=true`, set by the .NET base images) or when
you opt in with `Mock__ListenAny=true`. Other hosts can then reach it, and it has no authentication.

```bash
curl --cacert "$HOME/.aspnet/https/mock.pem" https://localhost:8080/orders/4711
# {"id":"A-1","quantity":1}
curl --cacert "$HOME/.aspnet/https/mock.pem" -H "X-Mock-Scenario: order-not-found" https://localhost:8080/orders/4711
# {"title":"Order not found"}   (status 404)
```

`MockHosting` is one of:

| Value | Result |
|---|---|
| `InProcess` (default) | No entry point, for tests. A `Microsoft.NET.Sdk.Web` project then needs `<OutputType>Library</OutputType>` |
| `Standalone` | Entry point with Kestrel on `localhost` |
| `Container` | Entry point on all interfaces inside a container, the four settings above below `MockHosting` are required |

## HTTPS

`<MockHttps>true</MockHttps>` makes the entry point of `Standalone` and `Container` serve every port over HTTPS only,
also the custom ports of definitions and `/_mock/health`. The mock does not listen on HTTP and does not redirect: the
first request of a client would still send its token unencrypted. Without the setting or with `false` the mock serves
HTTP. `InProcess` and [`MockHost`](#tests) use no network and are not affected.

Without a certificate the start fails, there is no fallback to HTTP. Kestrel reads the certificate from its usual
settings, `Kestrel__Certificates__Default__Path`, `__KeyPath` and `__Password`, and otherwise takes the development
certificate. The start fails if `Kestrel:Endpoints` settings exist, because they would replace the addresses of the
mock, also with HTTP ones.

> [!CAUTION]
> The development certificate is for development only, do not use it on a public host. HTTPS does not add
> authentication. Never add a certificate, its private key or its password to the project, the image or the repository.

### Trusting the certificate

| System | Trust for browsers and the certificate store |
|---|---|
| Windows, macOS | `dotnet dev-certs https --trust` |
| Linux | `dotnet dev-certs https --trust` covers only some clients, see [Microsoft's notes for Linux](https://learn.microsoft.com/aspnet/core/security/enforcing-ssl#linux-specific-considerations) |

A single client does not need that: pass the exported certificate to it, such as `curl --cacert`. The certificate is
valid for `localhost` and `127.0.0.1`.

## Request log

A `Standalone` or `Container` mock does not log its requests. Set `Logging__LogLevel__Microsoft.AspNetCore=Information`
to see them.

## Definitions

Swagger 2.0 and OpenAPI 3.0, 3.1 and 3.2, each as JSON or YAML. `Name` (default: the file name) becomes the namespace
`<RootNamespace>.<Name>` and the prefix of the generated types. What is not supported is reported as a
[diagnostic](diagnostics.md).

```xml
<ItemGroup>
  <ApiMocksSpec Include="orders.yaml" Name="Orders" />
  <ApiMocksSpec Include="payments.json" Name="Payments" Port="8081" />
</ItemGroup>
```

Requests keep the path of the definition, including the base path of its first `servers` entry (Swagger 2.0:
`basePath`). All definitions share port 8080; if two of them would answer the same requests, the build fails
([NAM0010](diagnostics.md#nam0010)) and you give one of them another `Port`.

References to other files are described under [external references](diagnostics.md#external-references).

### Definitions by URL

```xml
<ApiMocksSpec Include="https://api.example.com/openapi.json" Name="Payments" />
```

```bash
dotnet build -t:UpdateApiMocksSpecs                    # load all URLs
dotnet build -t:UpdateApiMocksSpecs -p:Spec=Payments   # only one
```

If a copy is not checked in, for example because of its size, load it with
`dotnet build -t:RestoreApiMocksSpecs`. It accepts only the content which the lock file describes
([NAM1011](diagnostics.md#nam1011)) and never changes the lock file. `UpdateApiMocksSpecs` accepts whatever the server
sends.

The copy is stored in `specs/` together with `specs/apimocks.lock.json`; check both in. A normal build never accesses
the network. Only `https` is allowed (`http` for loopback addresses), URLs with user name or password are rejected, and
a protected definition has to be downloaded by you and included as a file. Do not put a secret into the URL: the project
file and detailed build logs contain it.

### Path parameters with several segments

A path parameter takes one segment, as OpenAPI says. It also takes `/`, as in `/contents/src/app.cs`, if the definition
marks it with `x-multi-segment: true` (GitHub), `x-ms-skip-url-encoding: true` (Azure) or `allowReserved: true`, and it
is a whole segment of the path. Nothing has to be set in the project. Other segments may follow, as in
`/branches/{branch}/protection`: the longest match from the end wins, and a route of single segments wins over both.
One parameter of a path can take several segments.

## Responses

Without a scenario an operation answers with its lowest 2xx status (else `default` as 200, else the lowest status). The
body is the first available of: example of the media type, example or `default` of the schema, a value generated from
type and format. Generated values are always the same.

Requests are checked: unknown route 404, unknown method 405, invalid path, query or header parameter or JSON body 400, body above 1 MiB
413. The header `X-Mock-Error` marks such an answer. Cookies, forms and multipart bodies are not checked, neither are
constraints such as `minimum`, `maxLength` or `pattern`; the build names the ones of a definition as
[NAM0015](diagnostics.md#nam0015).

`GET /_mock/health` and `GET /_mock/scenarios` are available on every port.

### Unions

A `oneOf` or `anyOf` without `discriminator` becomes a union type, if the JSON types of its members differ: at most one
string, number, boolean, array and object each. The mock picks the member by the first token of a value.

```csharp
mock.GetPet.Respond200(new GetPetResponse(new Cat { Name = "Tom" }));
```

The class has the C# 15 union pattern, so the constructor may be left out. Other unions without `discriminator` are a
`JsonElement` with a warning.

## Scenarios

A scenario is a class with `[MockScenario]`, a parameterless constructor and the `I<Name>Scenario` interface of one or
more definitions. This is the one of the template:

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

The builder has one member per operation, named after the `operationId` (without one after method and path, such as
`GetOrdersId`), and one `Respond<status>` method per response of the definition.

- `When(...)` restricts a rule to matching requests. The request has the path, query and header parameters and the body.
  Rules with `When` are tried in the order written, the rule without applies if none matches.
  All rules of a request see the same request object, so do not change it or its body in a predicate.
- `Delay(TimeSpan.FromSeconds(30))` waits before the response; without a `Respond...` it delays the one of the
  definition.
- `RespondRaw(status, contentType, body)` sends anything, also what the definition does not allow.
- An operation without a matching rule is left to the next active scenario, then to the definition.

Scenarios are selected by, in this order of priority:

1. the header `X-Mock-Scenario`
2. the start of the instance: `Mock__Scenario` as environment variable, or the `scenario` argument of `MockHost`
3. `[MockScenario("name", Default = true)]`

Header and `Mock__Scenario` take a comma-separated list. An unknown name stops the start, in the header it is answered
with 400 and the valid names.

## Behaviors

A behavior is a rule for all operations, whatever scenario is active. It is a class with a parameterless
constructor which implements `IMockBehavior`. No attribute is needed:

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

`GET /orders/0` is now answered with 400, the header `X-Mock-Error: invalid-request` and
`{"error":"path parameter 'id': must be 1 or greater"}`. The value sent by the client is not repeated.

> [!NOTE]
> `EndsWith("id", StringComparison.OrdinalIgnoreCase)` also matches names such as `paid` or `grid`. A more exact filter:
>
> ```csharp
> p => p.Name == "id"
>     || p.Name.EndsWith("Id", StringComparison.Ordinal)
>     || p.Name.EndsWith("_id", StringComparison.Ordinal)
>     || p.Name.EndsWith("-id", StringComparison.Ordinal)
> ```

- **Order:** validation against the definition, then behaviors, then scenarios, then the response of the definition. A
  behavior always applies, no scenario can switch it off. The first rejection wins: behaviors in the order of their class
  names, rules in the order written.
- **Parameters:** path, query and header parameters, of lists every item. Cookies, the headers `Accept`,
  `Content-Type` and `Authorization` are not covered, for members of the body see below. Query parameters with another `style` or
  `explode` than the default are not checked by the mock and behaviors do not see them either.
- **Filter:** called once per parameter at startup, not per request. It sees `Name` (as in the definition),
  `Location` and `Operation` (the name of the member of the scenario builder).
- **Predicate:** called for every value, possibly in parallel.

`Parameters<T>` concerns the parameters whose values a `T` can hold:

| `T` | Parameters of the definition |
|---|---|
| `long` | all integers, also `int32` |
| `int` | `integer` with format `int32` |
| `double` | numbers and integers |
| `bool`, `Guid`, `DateOnly`, `DateTimeOffset` | `boolean`, and `string` with format `uuid`, `date`, `date-time` |
| `string` | `string` without one of these formats |

An ID which the definition declares as `string` is therefore not covered by `Parameters<long>`.

Another status and body than 400:

```csharp
mock.Parameters<long>(p => p.Name == "id")
    .RejectWhen(id => id < 1, 404, "application/json", """{"title":"Not found"}""");
```

A rule which matches no parameter, a rule without `RejectWhen` and a behavior without rule stop the start.

### Request bodies

`Members<T>` concerns values in every JSON request body, found by the name of their property, also in nested objects
and lists:

```csharp
mock.Members<long>(m => m.Name == "quantity").RejectWhen(q => q < 1, "must be 1 or greater");
```

The answer is `{"error":"body member 'items[].quantity': must be 1 or greater"}`, it names the member and never its
value. The filter is called once at startup and sees `Operation`, `Method`, `Path`, `Name` and `Member`. Of each
operation up to 200 values down to 7 levels are known, values of schemas without a type are not.

`Body<T>` concerns every operation whose request body has the schema `T`, with the generated type and therefore checked
by the compiler:

```csharp
mock.Body<Order>().RejectWhen(order => order.Quantity < 1, "quantity must be 1 or greater");
```

`T` is the generated class of the body. Lists, single values and unions with a discriminator have no such class, use
`Members<T>` for them. `mock.Post.Body<Order>()` and `mock.Body<Order>(o => o.Operation == "CreateOrder")` limit the
rule. The reason is all the answer says after `request body:`, so name the member in it.

A body is only checked if it was sent as JSON. It is parsed once per request, not per rule.

The mock only describes request bodies if its code writes `Members<…>` or `Body<…>`. A rule from a referenced library
is not seen, so it matches nothing and stops the start.

### Definitions and operations

A class which implements `IMockBehavior` applies to all definitions. One which implements the generated
`I<Name>Behavior` applies to that definition only and configures `<Name>BehaviorBuilder`, with one `Configure` per
interface:

| Interfaces of the class | Applies to |
|---|---|
| `IMockBehavior` | all definitions |
| `IOrdersBehavior` | `Orders` only |
| `IOrdersBehavior, IPaymentsBehavior` | exactly these two, each with its own rules |

The typed builder has a member per operation and parameter. A name which the definition does not have breaks the
build, and the type of the value comes from the definition:

```csharp
public sealed class PositiveIds : IOrdersBehavior, IPaymentsBehavior
{
    public void Configure(OrdersBehaviorBuilder mock)
    {
        mock.GetOrder.Id.RejectWhen(id => id < 1, "must be 1 or greater");

        // The members of MockBehaviorBuilder work as well, for all operations of Orders.
        mock.Get.Parameters<long>(p => p.Name == "id").RejectWhen(id => id < 1, "must be 1 or greater");
    }

    public void Configure(PaymentsBehaviorBuilder mock) =>
        mock.GetPayment.Id.RejectWhen(id => id < 1, "must be 1 or greater");
}
```

A class which implements `IMockBehavior` and `I<Name>Behavior` has both kinds of rules. Classes are also found through a
base class or an own interface; abstract classes are not registered, their subclasses are. To switch a behavior off,
remove the interface or exclude the file.

`Get`, `Post`, `Put`, `Patch`, `Delete`, `Head`, `Options`, `Trace` and `Query` limit a rule to one HTTP method,
`Method("LINK")` to any other one, such as those of `additionalOperations`. The filter sees `Operation`, `Method` (upper case), `Path` (as in the definition, with
base path), `Name` and `Location` of each parameter:

```csharp
// Creating with POST and reading with GET have different rules.
mock.Get.Parameters<long>(p => p.Name == "id").RejectWhen(id => id < 1, "must be 1 or greater");
mock.Post.Parameters<long>(p => p.Name == "id").RejectWhen(id => id < 1000, "must be 1000 or greater");
```

One operation: `p => p.Operation == "GetOrder" && p.Name == "id"`.

## Tests

`NetEvolve.ApiMocks.Testing` runs one definition in process, without network. Reference it and the mock project from a
`net11.0` test project (here with [TUnit](https://tunit.dev)):

```xml
<ItemGroup>
  <PackageReference Include="NetEvolve.ApiMocks.Testing" Version="0.0.0-local" />
  <ProjectReference Include="../Shop.Mock/Shop.Mock.csproj" />
</ItemGroup>
```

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

## Container

```bash
dotnet publish -c Release -t:PublishContainer
```

The image contains no certificate. Export the development certificate with a password of your choice to a folder outside
of the project. This writes `mock.pem` (certificate) and `mock.key` (encrypted private key). Mount both read-only.

Linux and macOS (bash):

```bash
read -rsp 'Certificate password: ' Kestrel__Certificates__Default__Password && export Kestrel__Certificates__Default__Password
mkdir -p "$HOME/.aspnet/https"
dotnet dev-certs https -ep "$HOME/.aspnet/https/mock.pem" --format PEM -p "$Kestrel__Certificates__Default__Password"

docker run -p 127.0.0.1:8080:8080 --user "$(id -u):$(id -g)" \
  -v "$HOME/.aspnet/https/mock.pem:/https/mock.pem:ro" \
  -v "$HOME/.aspnet/https/mock.key:/https/mock.key:ro" \
  -e Kestrel__Certificates__Default__Path=/https/mock.pem \
  -e Kestrel__Certificates__Default__KeyPath=/https/mock.key \
  -e Kestrel__Certificates__Default__Password \
  mocks/shop-mock

curl --cacert "$HOME/.aspnet/https/mock.pem" https://localhost:8080/orders/4711
```

Windows (PowerShell 7.1 or later, Docker Desktop):

```powershell
$env:Kestrel__Certificates__Default__Password = Read-Host 'Certificate password' -MaskInput
New-Item -ItemType Directory -Force "$env:USERPROFILE\.aspnet\https" | Out-Null
dotnet dev-certs https -ep "$env:USERPROFILE\.aspnet\https\mock.pem" --format PEM -p $env:Kestrel__Certificates__Default__Password

docker run -p 127.0.0.1:8080:8080 `
  -v "$env:USERPROFILE\.aspnet\https\mock.pem:/https/mock.pem:ro" `
  -v "$env:USERPROFILE\.aspnet\https\mock.key:/https/mock.key:ro" `
  -e Kestrel__Certificates__Default__Path=/https/mock.pem `
  -e Kestrel__Certificates__Default__KeyPath=/https/mock.key `
  -e Kestrel__Certificates__Default__Password `
  mocks/shop-mock
```

The process in the image does not run as root (uid 1654) and has to be able to read both mounted files. On Linux,
`dotnet dev-certs` creates them readable for you only. `--user` above runs the container with your user, do not use it
if you are root. Alternatively keep the user of the image and grant it access with an ACL:
`setfacl -m u:1654:r "$HOME/.aspnet/https/mock.pem" "$HOME/.aspnet/https/mock.key"`. Do not make the key readable for
everybody.
`-e Mock__Scenario=order-not-found` selects a scenario as described above.

Keep the `127.0.0.1:` prefix: `-p 8080:8080` publishes the mock on every interface of the host. Add one `-p` for each
additional `Port`.

- The mock is compiled with Native AOT, which does not cross-compile between operating systems. Publish on Linux (CI or
  WSL) with `clang` installed, on a distribution which is not newer than the one of the base image (Ubuntu 26.04
  `resolute`), or in the image `mcr.microsoft.com/dotnet/sdk:11.0-resolute-aot`.
- Debug symbols are not part of the image, they stay in the folder `native` of the build output. Set
  `CopyOutputSymbolsToPublishDirectory` to `true` to publish them.
- `PublishContainer` pushes into the local Docker daemon. Without one, add
  `-p:ContainerArchiveOutputPath=mock.tar.gz` to write an archive.
- **One architecture per image:** the image has the architecture of the machine which builds it. Build x64 on x64 and
  arm64 on arm64 (both are tested in CI). There is no combined multi-arch manifest; push each image under its own tag,
  for example with `-p:ContainerImageTag=1.0-arm64`.
- `nuget.config`, `global.json` and the `AdditionalFiles` of the project are not published, also if they are content.
- The Web SDK writes no `web.config` and no manifest of static web assets: the mock serves no static files.
- The image contains no shell, check health from outside over HTTPS, or HTTP without `MockHttps`.

### Size against diagnostics

A `Container` mock is built smaller by default. Each property can be set back in the project file.

| Property | Default of the mock | What is missing then |
|---|---|---|
| `StackTraceSupport` | `false` | Logged exceptions have no readable stack trace |
| `IlcFoldIdenticalMethodBodies` | `true` | A stack trace can name the wrong method |
| `MetricsSupport` | `false` | `dotnet-counters` and OpenTelemetry metrics of the mock |
| `HttpActivityPropagationSupport` | `false` | Trace headers are not passed on by HTTP clients of your code |
