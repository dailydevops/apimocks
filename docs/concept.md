# NetEvolve.Understudy: Concept

As of 2026-12-30, draft.

Technical statements are marked **[verified]** (documented or visible in package data, see sources) or **[to check]** (a spike has to show it). Everything else is a design decision. Package, type and property names are proposals.

## 1. Goal

One or more OpenAPI definitions are turned into a standalone API mock at build time. It lives in its own project, can be referenced from tests and ships as a very small container.

**Benefits over existing mock servers**

- Scenarios are C# code against generated types. An incompatible spec change breaks the build of the mock instead of a test later on.
- The container holds only the mocks of this project: no spec file, no parser, no .NET runtime.
- The same scenarios run in .NET tests, locally and in the container.

**Non-goals for v1**

- State between calls (a POST creates, a GET reads)
- Setting single responses from a test (`mock.GetOrder.Returns(...)`)
- Admin API, record and replay, proxy mode
- Authentication checks: `security` in the spec is not evaluated, an info diagnostic says so
- Generating Kubernetes, Bicep or Compose files

## 2. Decisions

| Topic | Decision |
|---|---|
| Name | `NetEvolve.Understudy` for packages and namespaces. Small TypeScript projects with the same name and a similar purpose are known and accepted (section 10). The NuGet prefix `NetEvolve.` belongs to the project owner. Trademark rights were not checked |
| Publication | Open source (MIT) on NuGet.org |
| Project shape | Own, referenceable mock project |
| Behavior | Examples from the spec plus named scenarios, stateless |
| Spec formats | Swagger 2.0, OpenAPI 3.0, 3.1 and 3.2, each JSON and YAML |
| Definitions per mock | One or more, under their original paths on one port, own port on conflict |
| Spec source | Local file or URL, URLs with a checked-in copy |
| Active scenarios | Any number at once |
| Invalid requests | Rejected with 400 and a reason |
| .NET version | .NET 11 only |
| Hosting | Selectable in the mock project, main target is the container |
| Changing responses without rebuild | Optional, after v1 |

## 3. Developer experience

Create a project, preferably with `dotnet new understudy`:

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <MockHosting>Container</MockHosting>
    <MockHttps>true</MockHttps>

    <PublishAot>true</PublishAot>
    <InvariantGlobalization>true</InvariantGlobalization>
    <ContainerFamily>resolute-chiseled</ContainerFamily>
    <ContainerRepository>mocks/shop</ContainerRepository>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NetEvolve.Understudy" Version="0.1.0" />
    <UnderstudySpec Include="orders.yaml" Name="Orders" />
    <UnderstudySpec Include="payments.json" Name="Payments" />
  </ItemGroup>
</Project>
```

Without further code the mock already returns the responses from the spec.

Add a scenario:

```csharp
[MockScenario("order-not-found")]
public sealed class OrderNotFound : IOrdersScenario
{
    public void Configure(OrdersScenarioBuilder mock)
    {
        // applies to this ID only, all other calls keep the default
        mock.GetOrder
            .When(r => r.OrderId == "4711")
            .Respond404(new Problem { Title = "Order not found" });

        mock.CreateOrder.Delay(TimeSpan.FromSeconds(30));
    }
}
```

`IOrdersScenario`, `GetOrder`, `Respond404` and `Problem` come from the spec. Responses the spec does not define do not exist as methods. For deliberate contract violations there is `RespondRaw(status, contentType, body)`.

In a test:

```csharp
await using var mock = await MockHost.StartAsync<OrdersMock>(scenario: "order-not-found");
HttpClient client = mock.CreateClient();
```

As a container:

```bash
dotnet publish /t:PublishContainer
docker run -p 8080:8080 -e Mock__Scenario=order-not-found mocks/shop
```

Because of AOT the publish has to run on Linux: in CI, in WSL or in the image `sdk:11.0-resolute-aot`.

## 4. Behavior

### Multiple definitions

A mock project holds any number of definitions, also in different formats and versions. All run in one process.

- **Address:** original path, `/<base path of the spec>/<path>`, for example `/v1/orders/4711`. The base path comes from the first `servers` entry, for Swagger 2.0 from `basePath`. Clients only swap host and port.
- **Port:** all definitions share the default port 8080.
- **Conflict:** two definitions on the same port could answer the same request (same method, overlapping path patterns, including `/orders/{id}` and `/orders/search`). The build fails and names both locations. Nothing is silently shadowed.
- **Resolution:** move one definition to its own port. The port is added as `ContainerPort` to the image. Definitions sharing a custom port are checked for conflicts the same way.

  ```xml
  <UnderstudySpec Include="payments.json" Name="Payments" Port="8081" />
  ```

- **Within one definition:** literal segments win over parameters. Paths which routing cannot tell apart, such as `/a` and `/a/` or `/files/v-{x}` and `/files/{y}.json`, mock only the first one and report a warning for the others. Paths with the same signature and different methods are all mocked without a warning.
- **Port detection:** by the local port of the connection, not the `Host` header. Otherwise every mapping such as `docker run -p 9000:8081` would fail.
- **Types:** each definition gets its own namespace such as `Shop.Mocks.Orders`. Schemas with equal names neither collide nor get merged.
- **Scenarios:** one class may implement several interfaces such as `IOrdersScenario` and `IPaymentsScenario`. Scenario names are unique across the project.
- **Reserved:** `/_mock/...` is available on every port and must not occur in any definition.
- **In tests:** `MockHost.StartAsync<OrdersMock>()` starts only this one API, so there are no conflicts.

A path prefix per API was rejected: clients calling paths with a leading `/` bypass it.

### Spec by URL

```xml
<UnderstudySpec Include="https://api.example.com/openapi.json" Name="Payments" />
```

```bash
dotnet build -t:UpdateUnderstudySpecs                    # load all URLs
dotnet build -t:UpdateUnderstudySpecs -p:Spec=Payments   # only one
```

- **Items:** an `Include` with a scheme is a URL. It needs a unique `Name` of letters, digits and `_`, which becomes the file name. `;` separates items and `%XX` is unescaped by MSBuild, write `%253B` or `%2520` to send `%3B` or `%20`.
- **Copy:** stored as `specs/<Name>.json` or `.yaml` and checked in. `specs/understudy.lock.json` records URL, SHA-256 of the copy (independent of line endings) and SHA-256 of the whole URL.
- **Build:** uses only the copy and never accesses the network. A missing copy or changed URL fails the build (`UST1005`) and names the command. A manually edited copy produces a warning (`UST1006`).
- **Loading:** HTTPS only, `http` only for loopback addresses. Every redirect (at most 5) is checked against the same rule, and `https` never redirects to `http`. Each definition is limited to 50 MiB and 100 seconds. If the response is a definition the generator cannot use, the old copy is kept. The copy is replaced atomically.
- **Build time:** checksums are only recomputed if a copy, the lock file, the project file or the URLs changed (MSBuild `Inputs`/`Outputs`). Without changes MSBuild skips compilation, so the generator does not run. In the IDE the incremental generator regenerates only changed definitions. A command-line recompile may parse the specs again, spike 1 measures that with a large spec.
- **Update:** the lock file also stores the `ETag` if the server sends one. A stored `ETag` is sent as `If-None-Match` while the copy is unchanged, and `304 Not Modified` keeps it. With an equal checksum the copy stays untouched.
- **Credentials:** URLs with user name and password are rejected. Protected specs are downloaded manually in v1 and included as a file.
- **Query strings:** sent to the server, but never logged by Understudy. The lock file stores the URL without query and fragment, a change is noticed by the hash. The URL in the project file and MSBuild logs of high verbosity still contain them, so do not put a secret there: keep it in a property which is set from the environment, or include a downloaded file. Secrets in the path are not detected.
- **External `$ref`:** not followed while loading, a diagnostic says so.
- **Implementation:** an MSBuild task shipped as source in the package and compiled by MSBuild on first use (`RoslynCodeTaskFactory`), with the loader of the generator, so that an update accepts what the build accepts. Nothing is downloaded besides the definitions.

No definition and no copy is published with the mock, also not as content of the Web SDK.

Local files use relative or absolute paths. Absolute paths only work on one machine and produce a warning.

### Response without a scenario

1. **Status:** lowest defined 2xx, else `default` as 200, else the lowest defined at all.
2. **Content**, first available source:
   1. Example on the media type (first of several `examples`)
   2. Example on the schema, then `default`
   3. Generated value: `const`, first `enum` value, else a fixed value by type and format honoring limits such as `minimum` and `minLength`

Generated values are always the same, never random, so tests are reproducible. Recursive schemas end at the first repetition if the field is optional or nullable, otherwise a diagnostic is reported. No matching value is computed for `pattern`, a diagnostic asks for an example.

### Behaviors

Rules for all operations, such as "IDs below 1 are answered with 400", are classes with `[MockBehavior]` and
`IMockBehavior`. The generated `I{Name}Behavior` limits one to definitions. They run after the validation and before
scenarios, which cannot switch them off. The parameters they concern are resolved once at startup.

### Scenario selection

| Priority | Way | Suited for |
|---|---|---|
| 1 | Header `X-Mock-Scenario` | Clients that set the header themselves |
| 2 | Instance start: parameter in a test, `Mock__Scenario` in the container | Default case |
| 3 | `[MockScenario("…", Default = true)]` in the mock project | Scenarios that always apply |
| 4 | None of the above | Responses from the spec |

The header only helps if the system under test forwards it, which it usually does not. Therefore **request-bound scenarios** with `When(...)` are the recommended way.

`When(...)` creates a rule of its own for one operation. Within a scenario the rules with `When` are tried in the order they were written and the first match wins; the rule without `When` applies if none matches. `Delay(...)` belongs to the rule it is called on, without a response it delays the one from the spec. A scenario without matching rule leaves the request to the next one. The request passed to the predicate has the path, query and header parameters and the body; enum values are read as their text or number.

`GET /_mock/scenarios` returns `{"scenarios":[...]}` with all names in ordinal order.

Any number of scenarios can be active, by header and `Mock__Scenario` as a comma-separated list. The levels complement each other in table order, within a list the first match wins. Default scenarios are ordered by name so the result is unambiguous.

Unknown scenarios abort the start. By header they result in 400 with the list of valid names.

A name consists of up to 100 letters, digits, `.`, `_` or `-` and is matched exactly; names which differ only in case are duplicates. The header and `Mock__Scenario` are limited to 4096 characters.

### Request validation

- Undefined route: 404. Undefined method: 405. The header `X-Mock-Error` shows that the mock and not the scenario answered.
- Invalid JSON, wrong type or missing required field: 400 with a reason.
- Checked are the JSON body and the path, query and header parameters. Bodies of other content types such as forms and multipart are accepted unchecked. Cookies are not checked.
- A body above 1 MiB: 413.
- Further constraints such as `maxLength` or `pattern` follow after v1.
- `GET /_mock/health` and `GET /_mock/scenarios` are reserved. The chiseled image has no shell, so health checks must come from outside over HTTP or HTTPS.

## 5. Architecture

```text
orders.yaml   ─┐
payments.json ─┴─AdditionalFiles─▶ Generator ──C#──▶ Mock project ─┬─▶ InProcess   (TestServer)
                                   │ Microsoft.OpenApi    │         ├─▶ Standalone  (Kestrel)
                                   └ intermediate model   │         └─▶ Container   (Native AOT)
                                     per definition       └── Runtime library
```

| Package | Content | In the container? |
|---|---|---|
| `NetEvolve.Understudy` | Generator and parser as analyzer, MSBuild targets, dependency on Runtime | No |
| `NetEvolve.Understudy.Runtime` | Routing, scenario selection, error responses, health | Yes |
| `NetEvolve.Understudy.Testing` | `MockHost` based on `TestServer`, referenced by test projects only | No |
| `NetEvolve.Understudy.Templates` | `dotnet new` template | No |

**Hosting levels.** `MockHosting` takes exactly one value, each level includes the previous one:

| Value | Result |
|---|---|
| `InProcess` | Mock definition only, no entry point |
| `Standalone` | Plus a generated entry point with Kestrel |
| `Container` | Plus a check that the AOT and container settings are complete |

Without `MockHosting` the value is `InProcess`. A `Microsoft.NET.Sdk.Web` project then needs `<OutputType>Library</OutputType>`, because there is no entry point. The `Standalone` entry point listens on `localhost` only, `Container` on all interfaces. With `MockHttps` `true`, which the template sets, both serve HTTPS only; certificates are mounted or come from `dotnet dev-certs` and are never part of the image ([usage](usage.md#https)).

AOT and container settings are visible in the project and come from the template. If the NuGet package set `PublishAot`, the value would not be known at restore, although the AOT compiler is loaded there **[to check]**.

**Generated code**

- DTOs for all reachable schemas
- JSON reading and writing with `Utf8JsonReader` and `Utf8JsonWriter`
- Fixed responses from the spec as UTF-8 bytes
- One `RequestDelegate` and one typed scenario builder per operation
- Scenario registration via `[MockScenario]`, without reflection

## 6. Technical decisions

**Source generator instead of MSBuild task.** A task writing `.cs` files before compilation would let the `System.Text.Json` and ASP.NET Core generators see the DTOs and keep the parser out of the compiler. The source generator wins because of direct IDE feedback and no generated files to manage. The generator core stays independent of Roslyn, so the **task remains a fallback** if spike 1 fails.

**Microsoft.OpenApi 3.x as parser.** Version 3.11.1 with `YamlReader` is MIT licensed, supports `netstandard2.0` and knows all four spec versions **[verified]**. The effort lies in mapping schemas. SharpYaml stays on 2.1.5 as required by the YamlReader.

**Own intermediate model.** All formats are converted into an immutable, value-comparable model. This keeps the incremental generator fast and version differences out of code generation.

**Own JSON code.** Generators do not see each other's output, and Native AOT forbids runtime code generation **[verified]**. For the same reason `RequestDelegate` instead of typed Minimal API lambdas.

**.NET 11 only.** Keeps the test matrix and image variants small. Test projects must also run on .NET 11 to reference the mock directly; older projects use the container. The generator itself stays on `netstandard2.0` because the compiler loads it that way, and needs the .NET 11 SDK.

**`resolute-chiseled` base image.** `runtime-deps` has no separate `-aot` variant for .NET 11 but offers `11.0-resolute-chiseled` **[verified]**. Builds run in `sdk:11.0-resolute-aot`: AOT cannot cross-compile between operating systems, and the binary only runs on the same or a newer Linux version **[verified]**.

**External `$ref` only via `AdditionalFiles`.** The generator accesses neither file system nor network. Missing files and URLs are errors.

## 7. Schema coverage in v1

| Construct | v1 |
|---|---|
| Objects, arrays, enums, primitives, common formats | Yes |
| nullable (3.0) and type arrays with `null` (3.1/3.2) | Yes |
| `additionalProperties` | Yes, as dictionary |
| `allOf` | Yes, merged |
| `oneOf` / `anyOf` with `discriminator` | Yes, as type hierarchy |
| `oneOf` / `anyOf` without `discriminator` | As `JsonElement`, with warning |
| `if`/`then`, `$dynamicRef`, `patternProperties` | No, with warning |
| `application/json` and `+json`, text, binary | Yes |
| Forms and multipart | Request accepted, content not checked |
| XML, webhooks, callbacks, streaming from 3.2 | No, with warning |

- **`allOf`:** the parts are merged into one type, a single reference keeps its type. `additionalProperties: false` rejects only properties which no part declares. Parts which contradict each other, and schemas which contain themselves, accept any value and report a warning.
- **`oneOf` / `anyOf`:** with `discriminator` the schema is an interface which the class of each variant implements. Variants have to be object schemas of `components`. Without a value in `mapping` the name of the schema is the value.
- **Swagger 2.0:** shared `body` and `formData` parameters are copied into their operations, up to 4 MiB of copies per definition; more is an error.

**Rule:** nothing is silently ignored. Every gap gets a diagnostic with an ID and, where possible, the location in the spec. Examples contradicting their schema produce a warning.

## 8. Risks and spikes

Before the actual build, in this order:

| # | Question | Passed if |
|---|---|---|
| 1 | **Does the parser load inside the compiler?** It brings `System.Text.Json` 8.0.5 and further dependencies that may collide with the compiler's versions. | A minimal generator reads a YAML spec in `dotnet build` (Windows, Linux), Visual Studio and Rider, and the parse time of a large spec is measured |
| 2 | **Does the AOT route work?** | Three endpoints run without AOT warnings in the chiseled image, size and startup time are measured |
| 3 | **Can a test project reference the AOT project?** References between self-contained and other executable projects raise NETSDK1150/1151 **[verified]**. | `dotnet test` runs, if necessary with `ValidateExecutableReferencesMatchSelfContained=false` from the testing package |
| 4 | **Can the mock project also ship as a NuGet package?** Web projects are not packable according to the docs **[verified]**. | `IsPackable=true` yields a package a foreign test project can use |

If 1 fails, the MSBuild task follows. If 4 fails, v1 offers project reference and container only.

**Further risks**

- **Image size:** roughly 20 to 40 MB are expected, which is an estimate. Spike 2 delivers the real value.
- **Scope:** four spec versions in v1 is a lot. The shared intermediate model limits that, the test matrix still grows.
- **Data in the image:** examples from the spec are shipped. They must not contain real customer data or credentials, which belongs prominently in the docs.
- **Confusion with a real service:** the mock checks no login and does not belong on a public network.

## 9. Roadmap

| Stage | Content |
|---|---|
| 0 · Spikes | The four questions of section 8 |
| 1 · Walking skeleton | OpenAPI 3.0 in JSON, multiple definitions with conflict check, simple schemas, examples from the spec, container |
| 2 · Scenarios | `[MockScenario]`, `When(...)`, delay, testing package |
| 3 · Formats | Spec by URL, YAML, 3.1, 3.2, Swagger 2.0, `allOf`, `oneOf`, diagnostics |
| 4 · v1.0 | Template, docs, multi-arch images (x64, arm64), test with large public specs |
| Later | JSON responses by mount, typed setup in tests, full schema validation, state |

The JSON mount deliberately comes later: the files should be validated against the spec at startup, which needs generated validators. Otherwise the parser would have to ship in the image.

## 10. Related work

A short search, not a full market analysis, found **no established tool with this scope**.

- [aspnetcore-openapi-source-generator](https://github.com/cristipufu/aspnetcore-openapi-source-generator): closest, generates a CRUD mock API from YAML with Roslyn.
- [Atc.Rest.Api.SourceGenerator](https://www.nuget.org/packages/Atc.Rest.Api.SourceGenerator): server and client code for real APIs, not a mock.
- [WireMock.Net.OpenApiParser](https://www.nuget.org/packages/WireMock.Net.OpenApiParser): creates WireMock mappings from OpenAPI. A good choice if generated types are not needed.
- [hortocam/understudy](https://github.com/hortocam/understudy) and [rspieker/understudy](https://github.com/rspieker/understudy): same name, small TypeScript projects.

## Sources

- [Native AOT: cross-compilation](https://learn.microsoft.com/dotnet/core/deploying/native-aot/cross-compile) and [limitations](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#limitations-of-native-aot-deployment)
- [Container settings of the .NET SDK](https://learn.microsoft.com/dotnet/core/containers/publish-configuration), image tags: `mcr.microsoft.com/v2/dotnet/runtime-deps/tags/list`
- [OpenAPI versions in Microsoft.OpenApi](https://learn.microsoft.com/dotnet/api/microsoft.openapi.openapispecversion), package data from NuGet.org
- [3.2 as default in ASP.NET Core 11](https://learn.microsoft.com/aspnet/core/breaking-changes/11/openapi-version-default-3-2)
- [NETSDK1150/1151](https://learn.microsoft.com/dotnet/core/compatibility/sdk/5.0/referencing-executable-generates-error)
- [dotnet pack: web projects](https://learn.microsoft.com/dotnet/core/tools/dotnet-pack)
- [Size of a minimal AOT app](https://learn.microsoft.com/aspnet/core/release-notes/aspnetcore-8.0#native-aot)
