# Mock of GitHub's REST API

A mock of a large, real definition, [GitHub's REST API description](https://github.com/github/rest-api-description)
(MIT license, fixed commit). It is a sample of this repository: it is **not provided or endorsed by GitHub**.

> [!CAUTION]
> The mock has no authentication: never expose it publicly. It is not GitHub, do not send it real tokens.

## Start it

No package is published yet ([#28](https://github.com/dailydevops/apimocks/issues/28)). From the root of a clone, pack
them into a local folder and add it as a source:

```bash
for project in NetEvolve.ApiMocks NetEvolve.ApiMocks.Runtime; do
  dotnet pack "src/$project" -c Release -o "$HOME/apimocks-feed" -p:IsPackable=true -p:Version=0.0.0-local
done
dotnet nuget add source "$HOME/apimocks-feed" --name apimocks-local
```

Then, in this folder, load the definition once (about 14.7 MB, it is not checked in) and start the mock:

```bash
dotnet build -t:UpdateApiMocksSpecs
dotnet dev-certs https
dotnet run -c Release
```

```bash
curl https://localhost:8080/repos/octocat/hello
curl -H "X-Mock-Scenario: repository-not-found" https://localhost:8080/repos/octocat/missing   # 404
curl https://localhost:8080/repos/octocat/hello/issues/comments/0                              # 400, behavior
```

Trusting the development certificate is described in [HTTPS](../../docs/usage.md#https).

## Generated code

The build writes the generated code to `Generated/`, which is not committed. Switch it off with
`-p:EmitCompilerGeneratedFiles=false`.

## What to expect

- The first build takes minutes, not seconds: about 2 minutes on a machine with 4 threads, longer under load.
- The build warns about what the mock does not support, such as response headers and `uniqueItems`
  ([NAM0003](../../docs/diagnostics.md)), and about examples which contradict their schema (NAM0013).
- Path parameters match one segment, so `contents/{path}` does not serve paths with `/`
  ([#80](https://github.com/dailydevops/apimocks/issues/80)).
- Responses are examples or generated values, there is no state between calls.
