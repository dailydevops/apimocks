#!/usr/bin/env bash
# Builds samples/github against the packed packages, starts it and calls the scenario and the behavior over HTTPS.
# The definition is third-party data: it is loaded from the fixed commit named in the project and checked against the
# checksum of the lock file. Everything is built outside of the repository. Needs Linux with openssl and curl.
# Usage: eng/github-sample.sh
set -euo pipefail

repository="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
pid=
trap '[[ -z "$pid" ]] || kill "$pid" 2>/dev/null || true; rm -rf "$work"' EXIT
export NUGET_PACKAGES="$work/packages"

for project in NetEvolve.ApiMocks NetEvolve.ApiMocks.Runtime; do
  dotnet pack "$repository/src/$project" -c Release -o "$work/feed" -p:IsPackable=true -p:Version=0.0.0-local \
    > "$work/pack.log" || { cat "$work/pack.log"; exit 1; }
done

mkdir -p "$work/mock/specs"
cp "$repository"/samples/github/*.cs "$repository/samples/github/GitHub.Mock.csproj" "$work/mock/"
cp "$repository/samples/github/specs/apimocks.lock.json" "$work/mock/specs/"
cd "$work/mock"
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

# A build without the copy names the command which loads it.
! dotnet build -c Release > missing.log 2>&1 || { echo 'the build passed without the definition'; exit 1; }
grep -q 'UpdateApiMocksSpecs' missing.log || { cat missing.log; exit 1; }

dotnet build -t:UpdateApiMocksSpecs > update.log 2>&1 || { cat update.log; exit 1; }
diff specs/apimocks.lock.json "$repository/samples/github/specs/apimocks.lock.json" ||
  { echo 'the lock file of the sample does not match the definition'; exit 1; }

start="$(date +%s)"
dotnet build -c Release > build.log 2>&1 || { grep -m20 ' error ' build.log; exit 1; }
echo "RESULT: build time $(($(date +%s) - start)) s"

# A certificate and password for this run only, removed with the work folder. Nothing is installed or trusted.
CERT_PASSWORD="$(openssl rand -hex 24)"
export CERT_PASSWORD
openssl req -x509 -newkey rsa:2048 -days 1 -passout env:CERT_PASSWORD -keyout "$work/dev.key" -out "$work/dev.pem" \
  -subj /CN=localhost -addext 'subjectAltName=DNS:localhost,IP:127.0.0.1' \
  -addext 'basicConstraints=critical,CA:FALSE' 2>/dev/null
export Kestrel__Certificates__Default__Path="$work/dev.pem"
export Kestrel__Certificates__Default__KeyPath="$work/dev.key"
export Kestrel__Certificates__Default__Password="$CERT_PASSWORD"

dotnet bin/Release/net11.0/GitHub.Mock.dll > mock.log 2>&1 &
pid=$!

call() { curl -sS --cacert "$work/dev.pem" -o body.json -w '%{http_code}' "$@"; }
base=https://localhost:8080
for _ in $(seq 60); do
  call "$base/_mock/health" >/dev/null 2>&1 && break
  sleep 1
done

expect() { # $1 = status, $2 = text of the body, rest = arguments of curl
  local status="$1" text="$2" actual
  shift 2
  actual="$(call "$@")"
  [[ "$actual" == "$status" ]] && grep -q "$text" body.json ||
    { echo "$*: expected $status with '$text', got $actual"; head -c 500 body.json; cat mock.log; exit 1; }
  echo "RESULT: $status $*"
}

expect 200 full_name "$base/repos/octocat/hello"
expect 404 'Not Found' -H 'X-Mock-Scenario: repository-not-found' "$base/repos/octocat/missing"
expect 400 'must be 1 or greater' "$base/repos/octocat/hello/issues/comments/0"
