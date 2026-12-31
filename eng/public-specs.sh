#!/usr/bin/env bash
# Builds a mock from large public OpenAPI definitions and reports the build time. A definition passes if its build
# succeeds with every operation, or fails with diagnostics of the generator only.
# The definitions are untrusted third-party data: they are not part of the repository, are downloaded from a fixed
# commit, verified against their SHA-256 and only read by the generator.
# Usage: eng/public-specs.sh [name...]
set -euo pipefail

repository="$(cd "$(dirname "$0")/.." && pwd)"
selected=" $* "
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir "$work/feed" "$work/projects"

# Windows runners use Git Bash; .NET needs native paths.
native() { if command -v cygpath >/dev/null; then cygpath -m "$1"; else echo "$1"; fi; }

github=https://raw.githubusercontent.com/github/rest-api-description/f6e4f83cce295bae027f1e53bb6d36c97c945f5e
stripe=https://raw.githubusercontent.com/stripe/openapi/c5e0ff9a895ac37de637b4f97ff0c0df47c86a5a
kubernetes=https://raw.githubusercontent.com/kubernetes/kubernetes/12d5950caa709ca1a6a2b2c504ab253cbd2e14ae

# name, extension, operations, SHA-256, URL
definitions="
Kubernetes20 json 1175 88c9b5183df1b30fab28bd297011144de14b26e43ee9f80edfbee43a6b1b0a02 $kubernetes/api/openapi-spec/swagger.json
Stripe30 json 612 7cff4cc46d0654101a36a3302f7544640f5f73e4f3cad6f264f0e23c19fa1776 $stripe/openapi/spec3.json
GitHub30 json 1307 4dce9e1717057156657c7206ad42bff60f6ca1e6982a4525d75ad5fcc2f1ceb3 $github/descriptions/api.github.com/api.github.com.json
GitHub30Yaml yaml 1307 1bba83d422ffcbe4d0f6402854096cecf907c9cdae38af8e80e01f5e429dc878 $github/descriptions/api.github.com/api.github.com.yaml
GitHub31 json 1307 c22fc38f0f62da11fcc7f19fd5487ce8887db02ec67b7675f1935c8729b9a13a $github/descriptions-next/api.github.com/api.github.com.json
"

for project in NetEvolve.Understudy NetEvolve.Understudy.Runtime; do
  dotnet pack "$repository/src/$project" -c Release -o "$(native "$work/feed")" \
    -p:IsPackable=true -p:Version=0.0.0-specs > "$work/pack.log" || { cat "$work/pack.log"; exit 1; }
done

cd "$work/projects"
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

echo "$(uname -srm), $(getconf _NPROCESSORS_ONLN) processors, .NET SDK $(dotnet --version)"
failed=0
while read -r name extension operations sha url; do
  [[ -n "$name" ]] || continue
  [[ "$selected" == "  " || "$selected" == *" $name "* ]] || continue

  mkdir "$name"
  spec="$name/$name.$extension"
  curl -fsS --proto =https --proto-redir =https --max-filesize 52428800 --max-time 300 -o "$spec" "$url"
  echo "$sha  $spec" | sha256sum -c --quiet -

  cat > "$name/$name.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NetEvolve.Understudy" Version="0.0.0-specs" />
    <UnderstudySpec Include="$name.$extension" />
  </ItemGroup>
</Project>
XML
  echo 'foreach (var (name, count) in UnderstudyDefinitions.All) Console.WriteLine($"{name}={count}");' > "$name/Program.cs"
  dotnet restore "$name/$name.csproj" > "$name/restore.log" || { cat "$name/restore.log"; exit 1; }

  # A new compiler process each time, so that no run profits from the one before.
  start="$(date +%s%N)"
  status=0
  dotnet build "$name/$name.csproj" -c Release --no-restore -tl:off -p:UseSharedCompilation=false \
    -p:ReportAnalyzer=true -v:detailed > "$name/build.log" 2>&1 || status=$?
  milliseconds=$((($(date +%s%N) - start) / 1000000))

  echo "== $name: $(wc -c < "$spec") bytes, build exit $status after $milliseconds ms"
  grep -m1 -A1 'Total generator execution time' "$name/build.log" | sed 's/^ */   /' || true
  # Each diagnostic once, the summary repeats it.
  grep -oE '(warning|error) [A-Z]+[0-9]+: .*' "$name/build.log" | sed 's/ \[[^]]*\]$//' | sort -u > "$name/diagnostics.log" || true
  awk '{ print "   " $1 " " $2 }' "$name/diagnostics.log" | sort | uniq -c

  # CS8032/CS878x: the generator failed to load or threw. Any other compiler message points at generated code.
  if grep -qE '(warning|error) CS[0-9]+' "$name/diagnostics.log"; then
    echo "   FAILED: compiler messages"
    grep -m10 -E ' CS[0-9]+' "$name/diagnostics.log"
    failed=1
  elif ((status == 0)); then
    output="$(dotnet "$name/bin/Release/net11.0/$name.dll" | tr -d '\r')"
    echo "   mocked operations: $output (definition: $operations)"
    [[ "$output" == "$name.$extension=$operations" ]] || { echo "   FAILED: operations are missing"; failed=1; }
  elif grep -E '^error ' "$name/diagnostics.log" | grep -qvE '^error UST' || ! grep -q '^error UST' "$name/diagnostics.log"; then
    echo "   FAILED: the build failed without a diagnostic of the generator"
    grep -m10 -E 'error' "$name/build.log"
    failed=1
  else
    grep -m10 '^error UST' "$name/diagnostics.log"
  fi

  [[ -z "${PUBLIC_SPECS_LOGS:-}" ]] || cp "$name/diagnostics.log" "$PUBLIC_SPECS_LOGS/$name.log"
done <<< "$definitions"

exit "$failed"
