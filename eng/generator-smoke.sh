#!/usr/bin/env bash
# Packs the generator and consumes it from an isolated project outside of the repository.
# Usage: eng/generator-smoke.sh [operations-in-large-spec]
set -euo pipefail

repository="$(cd "$(dirname "$0")/.." && pwd)"
operations="${1:-1000}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir "$work/feed" "$work/consumer"

# Windows runners use Git Bash; .NET needs native paths.
native() { if command -v cygpath >/dev/null; then cygpath -m "$1"; else echo "$1"; fi; }

dotnet pack "$repository/src/NetEvolve.Understudy" -c Release -o "$(native "$work/feed")" \
  -p:IsPackable=true -p:Version=0.0.0-smoke

cd "$work/consumer"
export NUGET_PACKAGES="$(native "$work/packages")"
cp "$repository/global.json" .

cat > nuget.config <<XML
<configuration><packageSources><clear />
  <add key="local" value="$(native "$work/feed")" />
  <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
</packageSources></configuration>
XML
echo '<Project />' > Directory.Build.props
echo '<Project />' > Directory.Build.targets
echo '<Project />' > Directory.Packages.props
cat > consumer.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NetEvolve.Understudy" Version="0.0.0-smoke" />
    <AdditionalFiles Include="small.yaml;large.yaml" />
  </ItemGroup>
</Project>
XML
echo 'foreach (var (name, count) in UnderstudyDefinitions.All) Console.WriteLine($"{name}={count}");' > Program.cs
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
grep -E 'UnderstudyGenerator|Total generator execution time' build.log | head -5
echo "large.yaml: $(wc -c < large.yaml) bytes, $operations operations"

output="$(dotnet bin/Release/net11.0/consumer.dll | tr -d '\r')"
echo "$output"
grep -qx 'small.yaml=2' <<< "$output"
grep -qx "large.yaml=$operations" <<< "$output"
