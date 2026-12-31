#!/usr/bin/env bash
# Publishes samples/container as AOT container against the packed packages, starts it and calls both APIs.
# Everything is built outside of the repository. Needs Linux with Docker and clang.
# AOT does not cross-compile here: the image has the architecture of the machine, which has to be the expected one.
# Usage: eng/container-smoke.sh [amd64|arm64]
set -euo pipefail

repository="$(cd "$(dirname "$0")/.." && pwd)"
expected_arch="${1:-$(docker version --format '{{.Server.Arch}}')}"
work="$(mktemp -d)"
image=mocks/shop:smoke
container=understudy-smoke
trap 'docker rm -f "$container" "$container-unknown" >/dev/null 2>&1 || true; rm -rf "$work"' EXIT
export NUGET_PACKAGES="$work/packages"

for project in NetEvolve.Understudy NetEvolve.Understudy.Runtime; do
  dotnet pack "$repository/src/$project" -c Release -o "$work/feed" -p:IsPackable=true -p:Version=0.0.0-smoke
done

cp -r "$repository/samples/container" "$work/mock"
cd "$work/mock"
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

dotnet publish -c Release -t:PublishContainer -p:ContainerImageTag=smoke -p:TrimmerSingleWarn=false > publish.log 2>&1 ||
  { cat publish.log; exit 1; }
cat publish.log
! grep -E 'warning (IL|AOT)[0-9]+' publish.log || { echo 'AOT or trim warnings'; exit 1; }
grep -q 'Generating native code' publish.log || { echo 'the mock was not compiled ahead of time'; exit 1; }

echo "RESULT: image size $(docker image inspect "$image" --format '{{.Size}}') bytes"
arch="$(docker image inspect "$image" --format '{{.Architecture}}')"
echo "RESULT: image architecture $arch"
[[ "$arch" == "$expected_arch" ]] || { echo "expected an $expected_arch image"; exit 1; }
echo "RESULT: binary size $(stat -c %s bin/Release/net11.0/*/publish/Shop.Mock) bytes"
user="$(docker image inspect "$image" --format '{{.Config.User}}')"
echo "RESULT: image user $user"
[[ -n "$user" && "$user" != 0 && "$user" != root ]] || { echo 'the image runs as root'; exit 1; }
ports="$(docker image inspect "$image" --format '{{json .Config.ExposedPorts}}')"
[[ "$ports" == *'8080/tcp'* && "$ports" == *'8081/tcp'* ]] || { echo "ports not exposed: $ports"; exit 1; }

docker create --name "$container" "$image" >/dev/null
# The size docker reports depends on its image store (compressed or not), the exported file system does not.
unpacked="$(docker export "$container" | wc -c)"
echo "RESULT: unpacked image size $unpacked bytes"
echo 'Largest files:'
docker export "$container" | tar -tv | sort -k3,3nr | awk 'NR <= 15 { print "  " $3 " " $6 }'
((unpacked < 50000000)) || { echo 'the image has to stay below 50 MB'; exit 1; }
files="$(docker export "$container" | tar -t)"
definitions="$(grep -E '(^|/)(orders|payments)\.(json|yaml)$|understudy\.lock\.json' <<< "$files" || true)"
! grep -E '\.(dbg|pdb)$' <<< "$files" || { echo 'debug symbols are in the image'; exit 1; }
[[ -z "$definitions" ]] || { echo "definitions are in the image: $definitions"; exit 1; }

for run in 1 2 3 4 5; do
  docker rm -f "$container" >/dev/null 2>&1 || true
  start=$(date +%s%N)
  docker run -d --name "$container" -p 127.0.0.1:8080:8080 -p 127.0.0.1:8081:8081 "$image" >/dev/null
  until curl -fs http://127.0.0.1:8080/_mock/health >/dev/null; do
    (($(date +%s%N) - start < 30000000000)) || { docker logs "$container"; exit 1; }
    sleep 0.01
  done
  echo "RESULT: run $run, docker run to first healthy response $((($(date +%s%N) - start) / 1000000)) ms"
done

uid="$(docker top "$container" -eo pid,uid | awk 'NR > 1 { print $2 }')"
echo "RESULT: process uid $uid"
[[ -n "$uid" && "$uid" != 0 && "$uid" != root ]] || { echo 'the process runs as root'; exit 1; }

expect() { # $1 = expected "body status", rest = curl arguments
  local expected="$1" actual
  shift
  actual="$(curl -sS -w ' %{http_code}' "$@")" || { docker logs "$container"; exit 1; }
  echo "$actual <- $*"
  # shellcheck disable=SC2053 # The expectation is a pattern.
  [[ "$actual" == $expected ]] || { docker logs "$container"; exit 1; }
}

expect 'Healthy 200' http://127.0.0.1:8081/_mock/health
expect '{"scenarios":\["order-not-found"\]} 200' http://127.0.0.1:8080/_mock/scenarios
expect '{"id":"A-1","quantity":1} 200' http://127.0.0.1:8080/orders/4711
expect ' 201' -H 'Content-Type: application/json' -d '{"id":"A-2"}' http://127.0.0.1:8080/orders
expect '*missing required property* 400' -H 'Content-Type: application/json' -d '{}' http://127.0.0.1:8080/orders
expect '{"id":"P-1","status":"settled"} 200' http://127.0.0.1:8081/payments/P-1
expect '*must be 1 or greater* 400' 'http://127.0.0.1:8080/orders/4711?customerId=0'
missing='{"title":"Order not found"} 404'
expect "$missing" -H 'X-Mock-Scenario: order-not-found' http://127.0.0.1:8080/orders/4711
expect '*order-not-found* 400' -H 'X-Mock-Scenario: unknown' http://127.0.0.1:8080/orders/4711

# The same scenario for the whole instance, and a start which has to fail.
docker rm -f "$container" >/dev/null
docker run -d --name "$container" -p 127.0.0.1:8080:8080 -e Mock__Scenario=order-not-found "$image" >/dev/null
curl -fsS --retry 100 --retry-delay 1 --retry-all-errors http://127.0.0.1:8080/_mock/health >/dev/null
expect "$missing" http://127.0.0.1:8080/orders/4711
! timeout 30 docker run --rm --name "$container-unknown" -e Mock__Scenario=unknown "$image" > unknown.log 2>&1 ||
  { echo 'an unknown scenario did not stop the start'; exit 1; }
grep -q 'valid names: order-not-found' unknown.log || { cat unknown.log; exit 1; }
