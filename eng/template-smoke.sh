#!/usr/bin/env bash
# Packs the template and the packages, instantiates the template outside of the repository and publishes the project
# with Native AOT and as container archive. Nothing is pushed anywhere. Needs Linux with clang.
# Usage: eng/template-smoke.sh [publish arguments]
set -euo pipefail

repository="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
mock=''
trap '[[ -z "$mock" ]] || kill "$mock" 2>/dev/null || true; rm -rf "$work"' EXIT
export NUGET_PACKAGES="$work/packages"

for project in NetEvolve.ApiMocks NetEvolve.ApiMocks.Runtime NetEvolve.ApiMocks.Templates; do
  dotnet pack "$repository/src/$project" -c Release -o "$work/feed" -p:IsPackable=true -p:Version=0.0.0-smoke
done

# Its own hive, so that the templates of the machine stay as they are.
hive=(--debug:custom-hive "$work/hive")
dotnet new install "$work/feed/NetEvolve.ApiMocks.Templates.0.0.0-smoke.nupkg" "${hive[@]}"

# Outside of the repository, with a name which is neither a namespace nor an image repository.
mkdir "$work/root"
cd "$work/root"
cp "$repository/global.json" .
echo '<Project />' > Directory.Build.props
echo '<Project />' > Directory.Build.targets
echo '<Project />' > Directory.Packages.props
cat > nuget.config <<XML
<configuration><packageSources><clear />
  <add key="local" value="$work/feed" />
  <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
</packageSources>
<packageSourceMapping>
  <!-- The packages are not published: they must never come from nuget.org. -->
  <packageSource key="local"><package pattern="NetEvolve.ApiMocks*" /></packageSource>
  <packageSource key="nuget.org"><package pattern="*" /></packageSource>
</packageSourceMapping></configuration>
XML
dotnet new apimocks -n My-Mock "${hive[@]}"
cd My-Mock

for setting in '<MockHosting>Container<' '<MockHttps>true<' '<PublishAot>true<' '<InvariantGlobalization>true<' \
  '<ServerGarbageCollection>false<' '<EventSourceSupport>false<' '<OptimizationPreference>Size<' \
  '<ContainerFamily>resolute-chiseled<' '<ContainerRepository>mocks/my-mock<' 'Version="0.0.0-smoke"'; do
  grep -qF "$setting" My-Mock.csproj || { echo "missing in the project: $setting"; cat My-Mock.csproj; exit 1; }
done

dotnet build -c Release -warnaserror

# The container goes into an archive: no daemon and no registry.
dotnet publish -c Release -t:PublishContainer -p:ContainerArchiveOutputPath="$work/image.tar.gz" \
  -p:TrimmerSingleWarn=false "$@" > publish.log 2>&1 || { cat publish.log; exit 1; }
! grep -E 'warning (IL|AOT)[0-9]+' publish.log || { echo 'AOT or trim warnings'; exit 1; }
grep -q 'Generating native code' publish.log || { echo 'the mock was not compiled ahead of time'; exit 1; }
[[ -s "$work/image.tar.gz" ]] || { cat publish.log; echo 'no container archive'; exit 1; }

binary=(bin/Release/net11.0/*/publish/My-Mock)

# Without a certificate the start fails. An empty HOME has no development certificate, the user's one stays untouched.
mkdir "$work/no-certificate"
! HOME="$work/no-certificate" timeout 30 "${binary[0]}" > missing.log 2>&1 ||
  { echo 'the mock started without a certificate'; exit 1; }
grep -q "dotnet dev-certs https" missing.log && grep -q 'Kestrel__Certificates__Default__Path' missing.log ||
  { echo 'no instruction for a missing certificate'; cat missing.log; exit 1; }

# Endpoints from the configuration would replace the HTTPS addresses.
! Kestrel__Endpoints__Http__Url=http://127.0.0.1:8081 timeout 30 "${binary[0]}" > endpoints.log 2>&1 ||
  { echo 'the mock started with Kestrel:Endpoints'; exit 1; }
grep -q "Kestrel:Endpoints:Http" endpoints.log || { echo 'the setting is not named'; cat endpoints.log; exit 1; }

# A certificate for this run only, it is removed with the work folder. Nothing is installed or trusted.
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -keyout "$work/dev.key" -out "$work/dev.pem" -subj /CN=localhost \
  -addext 'subjectAltName=DNS:localhost,IP:127.0.0.1' -addext 'basicConstraints=critical,CA:FALSE' 2>/dev/null
Kestrel__Certificates__Default__Path="$work/dev.pem" Kestrel__Certificates__Default__KeyPath="$work/dev.key" \
  "${binary[0]}" > mock.log 2>&1 &
mock=$!
curl -fsS --cacert "$work/dev.pem" --retry 30 --retry-delay 1 --retry-connrefused https://127.0.0.1:8080/_mock/health
echo
! curl -sS -m 10 http://127.0.0.1:8080/_mock/health || { echo 'the mock answers HTTP'; exit 1; }
expect() { # $1 = expected "body status", rest = curl arguments
  local expected="$1" actual
  shift
  actual="$(curl -sS --cacert "$work/dev.pem" -w ' %{http_code}' "$@")"
  echo "$actual <- $*"
  [[ "$actual" == "$expected" ]] || { cat mock.log; exit 1; }
}
expect '{"id":"A-1","quantity":1} 200' https://127.0.0.1:8080/orders/4711
expect '{"title":"Order not found"} 404' -H 'X-Mock-Scenario: order-not-found' https://127.0.0.1:8080/orders/4711
! grep -q 'Request starting' mock.log || { echo 'the requests are logged by default'; exit 1; }
