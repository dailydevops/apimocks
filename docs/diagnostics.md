# Diagnostics

Nothing of a definition is silently ignored: every gap has an ID. `NAM0xxx` comes from the source generator and can be
suppressed or raised like any compiler diagnostic, for example with `NoWarn` or `WarningsAsErrors`. `NAM1xxx` comes
from the MSBuild targets of the package.

Messages of the generator name the definition and, where possible, the place in it as JSON pointer. After a reference
to another file was copied into the definition, the pointer names the place of the copy.

## NAM0001

Error. The definition is not a valid OpenAPI document, a reference inside it cannot be resolved, or the copies of
referenced parts exceed their limit. Nothing is generated for the definition.

## NAM0002

Error. A `$ref` to something outside of the definition cannot be read: it is a URL, or the file is not an
`AdditionalFiles` item, is broken or does not contain the value. See [external references](#external-references).

## NAM0003

Warning. A part of the definition is not supported and ignored, such as `if`/`then`, `$dynamicRef`,
`patternProperties`, XML, callbacks or webhooks. The message says what happens instead.

It is also reported for a `discriminator` property which is not required. The mock names the variant in its responses
and rejects requests without the property.

## NAM0004

Information. The definition declares `security`. The mock does not check any login and must not be reachable from a
public network.

## NAM0005

Error. The OpenAPI version is not Swagger 2.0, OpenAPI 3.0, 3.1 or 3.2.

## NAM0006

Error. The name of a definition is not a C# identifier. Set `Name` on the `ApiMocksSpec` item.

## NAM0007

Error. Two definitions have the same name.

## NAM0008

Error. `Port` of an `ApiMocksSpec` item is not a port between 1 and 65535.

## NAM0009

Error. A path is below `/_mock`, which the mock reserves.

## NAM0010

Error. Two definitions answer the same requests on one port. Set another `Port` on one `ApiMocksSpec` item.

## NAM0011

Error. A class marked with `[MockScenario]` cannot be used as scenario.

## NAM0012

Error. Two scenarios have the same name.

## NAM0013

Warning. An `example`, `examples` entry or `default` contradicts its schema. It is still sent as written. `format` is
not checked.

## NAM0014

Error. A class which implements a behavior interface cannot be created: it is generic, not visible to the project or
has no parameterless constructor.


## NAM0015

Information. The definition restricts values with `minimum`, `maximum`, their exclusive forms, `minLength`,
`maxLength`, `pattern` or `minItems`. The message names the ones it found. Other constraints which are not checked,
such as `maxItems`, are reported as [NAM0003](#nam0003). The mock accepts requests which violate them; only examples are
checked against them, see [NAM0013](#nam0013). To reject such requests, write a behavior.
## NAM1001

Error. `MockHosting` is not `InProcess`, `Standalone` or `Container`.

## NAM1002

Error. `MockHosting` `Container` requires further properties in the project file.

## NAM1003

Error. `MockHosting` `Standalone` and `Container` require `OutputType` `Exe`.

## NAM1004

Warning. An `ApiMocksSpec` is an absolute path, which only works on one machine.

## NAM1005

Error. The checked-in copy of a definition given as URL is missing or the URL changed. Run
`dotnet build -t:UpdateApiMocksSpecs`.

## NAM1006

Warning. The checked-in copy was edited after it was loaded.

## NAM1007

Error. An `ApiMocksSpec` with a URL is not acceptable: its `Name`, its scheme or credentials in it.

## NAM1008

Error. A definition could not be loaded from its URL. An existing copy is kept.

## NAM1009

Error. `specs/apimocks.lock.json` cannot be read.

## NAM1010

Error. `MockHttps` is not `true` or `false`.

## NAM1011

Error. `RestoreApiMocksSpecs` did not get what `specs/apimocks.lock.json` describes: the definition is not in the lock
file with this URL, or the server sends other content. Nothing is written. If the change is intended, run
`dotnet build -t:UpdateApiMocksSpecs` and check the new lock file in.

## External references

A `$ref` may point to another file of the project, which has to be an `AdditionalFiles` item. The path is relative to
the file which contains the reference.

```xml
<ItemGroup>
  <ApiMocksSpec Include="orders.yaml" />
  <AdditionalFiles Include="common.yaml" />
</ItemGroup>
```

Neither the file system nor the network is accessed, URLs are never loaded. Referenced schemas become schemas of the
definition, named after the last part of the reference or the file. A definition given as URL cannot reference other
files. The Web SDK publishes `.json` files as content: remove a referenced one with
`<Content Remove="common.json" />`.
