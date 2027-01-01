#!/usr/bin/env bash
# Packs the generator, the runtime and the testing package and consumes them from isolated projects outside of the repository.
# Usage: eng/generator-smoke.sh [operations-in-large-spec]
set -euo pipefail

repository="$(cd "$(dirname "$0")/.." && pwd)"
operations="${1:-1000}"
work="$(mktemp -d)"
mock=''
server=''
# Windows cannot remove the folder of a running process, so wait until the mock has exited.
trap '[[ -z "$mock" ]] || { kill "$mock" 2>/dev/null; wait "$mock" 2>/dev/null; } || true; [[ -z "$server" ]] || kill "$server" 2>/dev/null || true; rm -rf "$work"' EXIT
mkdir "$work/feed" "$work/consumer" "$work/mock" "$work/shop" "$work/shop.tests"

# Windows runners use Git Bash; .NET needs native paths.
native() { if command -v cygpath >/dev/null; then cygpath -m "$1"; else echo "$1"; fi; }

for project in NetEvolve.ApiMocks NetEvolve.ApiMocks.Runtime NetEvolve.ApiMocks.Testing; do
  dotnet pack "$repository/src/$project" -c Release -o "$(native "$work/feed")" \
    -p:IsPackable=true -p:Version=0.0.0-smoke
done

# A pipeline may pack without building again, the generator has to be in that package too.
dotnet pack "$repository/src/NetEvolve.ApiMocks" -c Release --no-build -o "$(native "$work/no-build")" \
  -p:IsPackable=true -p:Version=0.0.0-smoke
# Git Bash on Windows runners has no unzip, the tar of Windows reads zip files.
list_zip() {
  if command -v unzip >/dev/null; then unzip -Z1 "$1"; else "$SYSTEMROOT/System32/tar.exe" -tf "$(native "$1")" | tr -d '\r'; fi
}
# The name of the core properties file differs with every package.
entries() { list_zip "$1/NetEvolve.ApiMocks.0.0.0-smoke.nupkg" | grep -v '\.psmdcp$' | sort; }
entries "$work/feed" | grep -qx 'analyzers/dotnet/cs/NetEvolve.ApiMocks.dll'
diff <(entries "$work/feed") <(entries "$work/no-build") || { echo 'packing with --no-build changes the package'; exit 1; }

cd "$work/consumer"
export NUGET_PACKAGES="$(native "$work/packages")"
cp "$repository/global.json" .

cat > nuget.config <<XML
<configuration><packageSources><clear />
  <add key="local" value="$(native "$work/feed")" />
  <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
</packageSources>
<packageSourceMapping>
  <!-- The packages are not published: they must never come from nuget.org. -->
  <packageSource key="local"><package pattern="NetEvolve.ApiMocks*" /></packageSource>
  <packageSource key="nuget.org"><package pattern="*" /></packageSource>
</packageSourceMapping></configuration>
XML
echo '<Project />' > Directory.Build.props
echo '<Project />' > Directory.Build.targets
echo '<Project />' > Directory.Packages.props
cat > consumer.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>
    <!-- The generated DTOs must not need reflection. -->
    <IsAotCompatible>true</IsAotCompatible><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NetEvolve.ApiMocks" Version="0.0.0-smoke" />
    <ApiMocksSpec Include="small.yaml;large.yaml;refs.yaml" />
    <AdditionalFiles Include="shared/responses.yaml" />
    <!-- Not a definition: without ApiMocksSpec metadata the generator has to ignore it. -->
    <AdditionalFiles Include="settings.json" />
  </ItemGroup>
</Project>
XML
echo 'foreach (var (name, count) in ApiMocksDefinitions.All) Console.WriteLine($"{name}={count}");' > Program.cs
echo '{}' > settings.json
# A definition may only reference files which are AdditionalFiles.
mkdir shared
echo 'Ok: { description: ok }' > shared/responses.yaml
cat > refs.yaml <<'YAML'
openapi: 3.0.3
info: { title: Refs, version: '1' }
paths:
  /refs:
    get: { responses: { '200': { $ref: 'shared/responses.yaml#/Ok' } } }
YAML
cat > small.yaml <<'YAML'
openapi: 3.0.3
info: { title: Small, version: '1' }
paths:
  /orders:
    get: { responses: { '200': { description: ok } } }
    post: { responses: { '201': { description: created } } }
YAML
{
  printf "openapi: 3.0.3\ninfo: { title: Large, version: '1' }\npaths:\n"
  for ((i = 0; i < operations; i++)); do
    printf "  /items%d/{id}:\n    get:\n      parameters:\n        - { name: id, in: path, required: true, schema: { type: string } }\n      responses:\n        '200':\n          description: ok\n          content:\n            application/json:\n              schema:\n                type: object\n                properties:\n                  id: { type: string }\n                  quantity: { type: integer, minimum: 1 }\n" "$i"
  done
} > large.yaml

dotnet build -c Release -p:ReportAnalyzer=true -p:UseSharedCompilation=false -v:detailed > build.log || { grep -E 'error|warning' build.log; exit 1; }
# CS8784/CS8785: the generator failed to load or threw.
! grep -E 'CS878[45]|CS8032' build.log
grep -E 'ApiMocksGenerator|Total generator execution time' build.log | head -5
echo "large.yaml: $(wc -c < large.yaml) bytes, $operations operations"

output="$(dotnet bin/Release/net11.0/consumer.dll | tr -d '\r')"
echo "$output"
grep -qx 'small.yaml=2' <<< "$output"
grep -qx 'refs.yaml=1' <<< "$output"
grep -qx "large.yaml=$operations" <<< "$output"

echo "== MockHosting"
cp global.json nuget.config Directory.*.props Directory.Build.targets "$work/mock"
cat > "$work/mock/orders.yaml" <<'YAML'
openapi: 3.0.3
info: { title: Orders, version: '1' }
paths:
  /orders/{id}:
    get:
      parameters:
        - { name: id, in: path, required: true, schema: { type: string } }
      responses:
        '200':
          description: ok
          content:
            application/json:
              schema:
                type: object
                properties:
                  id: { type: string, example: A-1 }
                  quantity: { type: integer, minimum: 1 }
  /orders:
    post:
      requestBody:
        required: true
        content:
          application/json:
            schema: { type: object, required: [id], properties: { id: { type: string } } }
      responses:
        '201': { description: created }
YAML
cp small.yaml "$work/mock/payments.yaml"
# Shares the default port with the orders under its own path, /refunds shares the custom port with the payments.
sed 's|/orders|/stock|' small.yaml > "$work/mock/stock.yaml"
# A .json definition: the Web SDK would publish it as content.
echo '{"openapi":"3.0.3","info":{"title":"Items","version":"1"},"paths":{"/items":{"get":{"responses":{"200":{"description":"ok"}}}}}}' > "$work/mock/items.json"
sed 's|/orders|/refunds|' small.yaml > "$work/mock/refunds.yaml"
sed 's|/orders|/absolute|' small.yaml > "$work/consumer/absolute.yaml"
cat > "$work/mock/ReservedIds.cs" <<'CS'
using NetEvolve.ApiMocks.Runtime;

public sealed class ReservedIds : IMockBehavior
{
    public void Configure(MockBehaviorBuilder mock) =>
        mock.Parameters<string>(p => p.Name == "id").RejectWhen(id => id == "0", "is reserved");
}
CS
cd "$work/mock"
cat > Mock.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework>
    <PaymentsPort Condition="'$(PaymentsPort)' == ''">8081</PaymentsPort></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NetEvolve.ApiMocks" Version="0.0.0-smoke" />
    <ApiMocksSpec Include="orders.yaml" Name="Orders" />
    <ApiMocksSpec Include="payments.yaml" Name="Payments" Port="$(PaymentsPort)" />
    <ApiMocksSpec Include="stock.yaml" Name="Stock" />
    <ApiMocksSpec Include="items.json" Name="Items" />
    <ApiMocksSpec Include="refunds.yaml" Name="Refunds" Port="8081" />
    <ApiMocksSpec Include="$(ExtraSpec)" Condition="'$(ExtraSpec)' != ''" />
  </ItemGroup>
</Project>
XML

build() { dotnet build Mock.csproj -c Release "$@" > build.log 2>&1; }
succeeds() { build "$@" || { grep -E 'error|warning' build.log; exit 1; }; }
fails() { # $1 = expected code, rest = build arguments
  local code="$1"
  shift
  ! build "$@" || { echo "expected $code, the build succeeded"; exit 1; }
  grep -q "error $code" build.log || { grep -E 'error|warning' build.log; exit 1; }
  echo "$code: $*"
}
container=(-p:MockHosting=Container -p:PublishAot=true -p:InvariantGlobalization=true
  -p:ContainerFamily=resolute-chiseled -p:ContainerRepository=mocks/smoke)

fails NAM1001 -p:MockHosting=standalone
fails NAM1001 -p:MockHosting=Kestrel
fails NAM1010 -p:MockHosting=Standalone -p:MockHttps=yes
fails NAM1010 -p:MockHosting=Standalone -p:MockHttps=True
fails NAM1002 -p:MockHosting=Container
for setting in PublishAot InvariantGlobalization ContainerFamily ContainerRepository; do
  fails NAM1002 "${container[@]}" "-p:$setting="
done
fails NAM1003 -p:MockHosting=Standalone -p:OutputType=Library

succeeds -p:MockHosting=InProcess -p:OutputType=Library
! grep -q 'NAM1004' build.log
succeeds -p:MockHosting=InProcess -p:OutputType=Library "-p:ExtraSpec=$(native "$work/consumer/absolute.yaml")"
grep -q 'warning NAM1004' build.log || { echo 'no warning for an absolute path'; exit 1; }

# Orders and payments both define POST /orders.
fails NAM0010 -p:MockHosting=InProcess -p:OutputType=Library -p:PaymentsPort=8080

succeeds "${container[@]}"
ports="$(dotnet msbuild Mock.csproj "${container[@]}" -getItem:ContainerPort | tr -d '\r')"
[[ "$(grep -c '"Identity": "8081"' <<< "$ports")" == 1 ]] || { echo "not one ContainerPort 8081: $ports"; exit 1; }

succeeds -p:MockHosting=Standalone
dotnet bin/Release/net11.0/Mock.dll > mock.log 2>&1 &
mock=$!
for port in 8080 8081; do
  curl -fsS --retry 30 --retry-delay 1 --retry-connrefused "http://localhost:$port/_mock/health"
  echo " on port $port"
done
response="$(curl -fsS -w ' %{http_code} %{content_type}' http://localhost:8080/orders/4711)"
echo "$response"
[[ "$response" == '{"id":"A-1","quantity":1} 200 application/json' ]]
response="$(curl -sS -w ' %{http_code}' -H 'Content-Type: application/json' -d '{}' http://localhost:8080/orders)"
echo "$response"
[[ "$response" == *'missing required property'*' 400' ]]
response="$(curl -sS -w ' %{http_code}' http://localhost:8080/orders/0)"
echo "$response"
[[ "$response" == *'is reserved'*' 400' ]]
for url in 8080/stock 8081/orders 8081/refunds; do
  curl -fsS -o /dev/null "http://localhost:$url" || { echo "no answer from $url"; exit 1; }
  echo "200 from $url"
done
kill "$mock"

dotnet publish Mock.csproj -c Release -p:MockHosting=Standalone -o "$(native "$work/publish")" > publish.log 2>&1 ||
  { cat publish.log; exit 1; }
[[ -f "$work/publish/Mock.dll" ]] || { echo 'nothing published'; exit 1; }
published="$(find "$work/publish" -name 'items.json' -o -name '*.yaml')"
[[ -z "$published" ]] || { echo "definitions are published: $published"; exit 1; }

echo "== Spec by URL"
# A local server stands in for the publisher of the definitions, http is allowed for localhost only.
mkdir -p "$work/url" "$work/remote/yaml"
cp "$work"/consumer/{global.json,nuget.config,Directory.*.props,Directory.Build.targets} "$work/url"
cat > "$work/remote/openapi.json" <<'JSON'
{"swagger":"2.0","info":{"title":"Payments","version":"1"},"host":"api.example.com","paths":{"/payments":{"get":{"responses":{"200":{"description":"ok"}}}}}}
JSON
cp "$work/mock/orders.yaml" "$work/remote/yaml/orders.yaml"
python="$(command -v python || command -v python3)"
: > "$work/server.log"
"$python" -u -m http.server 0 --bind 127.0.0.1 --directory "$(native "$work/remote")" > "$work/server.log" 2>&1 &
server=$!
port=''
for ((i = 0; i < 60; i++)); do
  port="$(sed -n 's/.* port \([0-9]*\).*/\1/p' "$work/server.log")"
  [[ -z "$port" ]] || break
  sleep 1
done
[[ -n "$port" ]] || { cat "$work/server.log"; exit 1; }

cd "$work/url"
# ?, * and / in the query are what MSBuild could mistake for a path or a wildcard.
cat > Mock.csproj <<XML
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework><MockHosting>Standalone</MockHosting>
    <PaymentsUrl Condition="'\$(PaymentsUrl)' == ''">http://localhost:$port/openapi.json?sig=s3cret&amp;x=a/*</PaymentsUrl></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NetEvolve.ApiMocks" Version="0.0.0-smoke" />
    <ApiMocksSpec Include="\$(PaymentsUrl)" Name="Payments" />
    <ApiMocksSpec Include="http://127.0.0.1:$port/yaml/orders.yaml" Name="Orders" Port="8081" />
  </ItemGroup>
</Project>
XML
update() { dotnet build Mock.csproj -t:UpdateApiMocksSpecs "$@" > update.log 2>&1 || { cat update.log; return 1; }; }

fails NAM1005
[[ ! -e specs ]]
! grep -q 'GET ' "$work/server.log" || { echo 'a normal build accessed the network'; exit 1; }

update -p:Spec=Payments
[[ -f specs/Payments.json && ! -e specs/Orders.yaml ]]
grep -qF '"GET /openapi.json?sig=s3cret&x=a/* HTTP' "$work/server.log" || { echo 'the URL was changed'; cat "$work/server.log"; exit 1; }
update
[[ -f specs/Orders.yaml ]]
! grep -q 's3cret' specs/apimocks.lock.json update.log || { echo 'the query string leaked'; exit 1; }

echo '<html>maintenance</html>' > "$work/remote/openapi.json"
! update > /dev/null || { echo 'an invalid download was accepted'; exit 1; }
grep -q 'error NAM1008' update.log
grep -q '"/payments"' specs/Payments.json || { echo 'the old copy is gone'; exit 1; }

# From here on nothing answers, the copies are all a build needs.
kill "$server"
server=''
succeeds -p:EmitCompilerGeneratedFiles=true -p:CompilerGeneratedFilesOutputPath=obj/generated
for name in Payments Orders; do
  [[ -n "$(find obj/generated -name "$name.Scenarios.g.cs")" ]] || { echo "nothing generated for $name"; exit 1; }
done
content="$(dotnet msbuild Mock.csproj -getItem:Content | tr -d '\r')"
! grep -q 'specs' <<< "$content" || { echo "the copies would be published: $content"; exit 1; }
dotnet publish Mock.csproj -c Release -o "$(native "$work/publish-url")" > publish.log 2>&1 || { cat publish.log; exit 1; }
published="$(find "$work/publish-url" -name 'Payments.json' -o -name '*.yaml' -o -name 'apimocks.lock.json')"
[[ -z "$published" ]] || { echo "copies are published: $published"; exit 1; }

printf '\n' >> specs/Orders.yaml
for _ in first second; do
  succeeds
  grep -q 'warning NAM1006' build.log || { echo 'no warning for an edited copy'; exit 1; }
done
sed -i '$d' specs/Orders.yaml
succeeds
! grep -q 'NAM1006' build.log
fails NAM1005 -p:PaymentsUrl=http://localhost:1/other.json
succeeds
rm specs/Orders.yaml
fails NAM1005
fails NAM1007 -p:PaymentsUrl=http://example.invalid/openapi.json

cd "$work/mock"
echo "== MockHost"
# A test project referencing an AOT mock project, which itself does not know the testing package.
for directory in shop shop.tests; do
  cp "$work"/consumer/{global.json,nuget.config,Directory.*.props,Directory.Build.targets} "$work/$directory"
done
cp orders.yaml "$work/shop"
cat > "$work/shop/Shop.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework><TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <MockHosting>Container</MockHosting><PublishAot>true</PublishAot><InvariantGlobalization>true</InvariantGlobalization>
    <ContainerFamily>resolute-chiseled</ContainerFamily><ContainerRepository>mocks/smoke</ContainerRepository></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NetEvolve.ApiMocks" Version="0.0.0-smoke" />
    <ApiMocksSpec Include="orders.yaml" Name="Orders" />
  </ItemGroup>
</Project>
XML
cat > "$work/shop/Missing.cs" <<'CS'
using NetEvolve.ApiMocks.Runtime;
using Shop.Orders;

[MockScenario("missing")]
public sealed class Missing : IOrdersScenario
{
    public void Configure(OrdersScenarioBuilder mock) =>
        mock.GetOrdersId.When(r => r.Id == "4711").RespondRaw(404, "text/plain", "missing");
}
CS
tunit="$(sed -n 's/.*Include="TUnit" Version="\([^"]*\)".*/\1/p' "$repository/Directory.Packages.props")"
cat > "$work/shop.tests/Shop.Tests.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NetEvolve.ApiMocks.Testing" Version="0.0.0-smoke" />
    <PackageReference Include="TUnit" Version="$tunit" />
    <ProjectReference Include="../shop/Shop.csproj" />
  </ItemGroup>
</Project>
XML
cat > "$work/shop.tests/Tests.cs" <<'CS'
using NetEvolve.ApiMocks.Testing;
using Shop.Orders;

public class Tests
{
    [Test]
    public async Task Scenario_IsBoundToTheRequest()
    {
        await using var mock = await MockHost.StartAsync<OrdersMock>(scenario: "missing");
        using var client = mock.CreateClient();
        using var missing = await client.GetAsync("/orders/4711");
        using var found = await client.GetAsync("/orders/1");

        await Assert.That(((int)missing.StatusCode, (int)found.StatusCode)).IsEqualTo((404, 200));
    }
}
CS
cd "$work/shop.tests"
dotnet test --project Shop.Tests.csproj -c Release > test.log 2>&1 || { cat test.log; exit 1; }
grep -E 'total|succeeded' test.log
deps="$(find "$work/shop/bin" -name Shop.deps.json)"
[[ -n "$deps" ]] || { echo 'no Shop.deps.json'; exit 1; }
! grep -qE 'ApiMocks\.Testing|TestHost' $deps || { echo 'the mock references the testing package'; exit 1; }
