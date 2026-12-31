#!/usr/bin/env bash
# Spikes #4 (AOT on chiseled), #5 (test project references the AOT project) and #6 (mock as NuGet package).
# Everything is generated outside of the repository.
# Usage: eng/aot-smoke.sh [--container]   (--container needs Linux with Docker and clang)
set -euo pipefail

repository="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
image=understudy-spike/mock
container=understudy-spike
trap 'docker rm -f "$container" >/dev/null 2>&1 || true; rm -rf "$work"' EXIT
export NUGET_PACKAGES="$work/packages"

cd "$work"
cp "$repository/global.json" .
echo '<Project />' > Directory.Build.props
echo '<Project />' > Directory.Build.targets
echo '<Project />' > Directory.Packages.props
cat > nuget.config <<XML
<configuration><packageSources><clear />
  <add key="local" value="$work/feed" />
  <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
</packageSources></configuration>
XML
mkdir feed Mock Tests PackageTests PublishAotPackage PublishAotConsumer

cat > Mock/Mock.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <PublishAot>true</PublishAot>
    <InvariantGlobalization>true</InvariantGlobalization>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <ContainerFamily>resolute-chiseled</ContainerFamily>
    <ContainerRepository>understudy-spike/mock</ContainerRepository>
  </PropertyGroup>
</Project>
XML
cat > Mock/Program.cs <<'CS'
var app = MockApp.Create(WebApplication.CreateSlimBuilder(args));
app.Run();

public static class MockApp
{
    public static WebApplication Create(WebApplicationBuilder builder)
    {
        var app = builder.Build();
        app.Map("/_mock/health", (RequestDelegate)(context => context.Response.WriteAsync("healthy")));
        app.Map("/v1/orders", (RequestDelegate)(context => context.Response.WriteAsync("[]")));
        app.Map("/v1/orders/{id}", (RequestDelegate)(context => context.Response.WriteAsync("{}")));
        return app;
    }
}
CS

tests() { # $1 = directory, $2 = reference item
  cat > "$1/$1.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <PackageReference Include="TUnit" Version="1.96.0" />
    <PackageReference Include="Microsoft.AspNetCore.TestHost" Version="11.*" />
    $2
  </ItemGroup>
</Project>
XML
  cat > "$1/Tests.cs" <<'CS'
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

public class MockTests
{
    [Test]
    public async Task Orders_are_served()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = MockApp.Create(builder);
        await app.StartAsync();

        using var client = app.GetTestClient();

        await Assert.That(await client.GetStringAsync("/v1/orders")).IsEqualTo("[]");
    }
}
CS
}

echo "== spike 3: project reference to the AOT project"
tests Tests '<ProjectReference Include="../Mock/Mock.csproj" />'
dotnet test --project Tests/Tests.csproj

echo "== spike 4: mock as NuGet package"
dotnet pack Mock -c Release -o feed -p:IsPackable=true -p:Version=0.0.0-smoke
tests PackageTests '<PackageReference Include="Mock" Version="0.0.0-smoke" />'
dotnet test --project PackageTests/PackageTests.csproj

echo "== PublishAot set by a NuGet package"
cat > PublishAotPackage/PublishAotPackage.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
  <ItemGroup><None Include="PublishAotPackage.props" Pack="true" PackagePath="build" /></ItemGroup>
</Project>
XML
echo '<Project><PropertyGroup><PublishAot>true</PublishAot></PropertyGroup></Project>' > PublishAotPackage/PublishAotPackage.props
dotnet pack PublishAotPackage -c Release -o feed -p:Version=0.0.0-smoke
cat > PublishAotConsumer/PublishAotConsumer.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="PublishAotPackage" Version="0.0.0-smoke" /></ItemGroup>
</Project>
XML
# Control: the same probe has to find the compiler in a project that sets PublishAot itself.
grep -qi "microsoft.dotnet.ilcompiler" Mock/obj/project.assets.json
dotnet restore PublishAotConsumer
if grep -qi 'microsoft.dotnet.ilcompiler' PublishAotConsumer/obj/project.assets.json; then
  echo "RESULT: AOT compiler restored"
else
  echo "RESULT: AOT compiler NOT restored"
fi

[[ "${1:-}" == "--container" ]] || exit 0

echo "== spike 2: AOT container"
dotnet publish Mock -c Release -t:PublishContainer -p:ContainerImageTag=smoke
echo "RESULT: image size $(docker image inspect "$image:smoke" --format '{{.Size}}') bytes"
echo "RESULT: binary size $(stat -c %s Mock/bin/Release/net11.0/*/publish/Mock) bytes"
docker image inspect "$image:smoke" --format 'RESULT: user {{.Config.User}}'

for run in 1 2 3 4 5; do
  docker rm -f "$container" >/dev/null 2>&1 || true
  start=$(date +%s%N)
  docker run -d --name "$container" -p 127.0.0.1:8080:8080 "$image:smoke" >/dev/null
  until curl -fs http://127.0.0.1:8080/_mock/health >/dev/null; do
    (( $(date +%s%N) - start < 30000000000 )) || { docker logs "$container"; exit 1; }
    sleep 0.01
  done
  echo "RESULT: run $run, docker run to first healthy response $(( ($(date +%s%N) - start) / 1000000 )) ms"
done
[[ "$(curl -fs http://127.0.0.1:8080/v1/orders/4711)" == "{}" ]]
