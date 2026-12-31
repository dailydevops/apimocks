namespace NetEvolve.Understudy.Tests.Unit;

using System;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

/// <summary>One synthetic API, written once per OpenAPI version.</summary>
internal static class Matrix
{
    public const string Swagger20 = """
        {
          'swagger': '2.0', 'info': { 'title': 't', 'version': '1' },
          'host': 'api.example.invalid', 'basePath': '/v1', 'schemes': [ 'https' ],
          'consumes': [ 'application/json' ], 'produces': [ 'application/json' ],
          'parameters': {
            'Trace': { 'in': 'header', 'name': 'trace', 'type': 'string' },
            'NewOrder': { 'in': 'body', 'name': 'body', 'required': true, 'schema': { '$ref': '#/definitions/Order' } }
          },
          'responses': { 'Missing': { 'description': 'missing' } },
          'paths': {
            '/orders/{id}': {
              'parameters': [ { 'in': 'path', 'name': 'id', 'required': true, 'type': 'integer', 'format': 'int32', 'minimum': 1 } ],
              'get': {
                'operationId': 'GetOrder',
                'parameters': [
                  { 'in': 'query', 'name': 'tags', 'type': 'array', 'items': { 'type': 'string' }, 'collectionFormat': 'multi' },
                  { '$ref': '#/parameters/Trace' }
                ],
                'responses': {
                  '200': {
                    'description': 'ok',
                    'schema': { '$ref': '#/definitions/Order' },
                    'examples': { 'application/json': { 'id': 'a-1', 'state': 'new', '$ref': 'data' } }
                  },
                  '404': { '$ref': '#/responses/Missing' }
                }
              }
            },
            '/orders': {
              'post': {
                'operationId': 'CreateOrder',
                'parameters': [ { '$ref': '#/parameters/NewOrder' } ],
                'responses': { '201': { 'description': 'created' } }
              }
            }
          },
          'definitions': {
            'Order': {
              'type': 'object', 'required': [ 'id' ],
              'properties': {
                'id': { 'type': 'string', 'readOnly': true, 'example': 'a-1' },
                'note': { 'type': 'string', 'x-nullable': true },
                'quantity': { 'type': 'integer', 'minimum': 1, 'exclusiveMinimum': true },
                'state': { 'type': 'string', 'enum': [ 'new', 'done' ], 'default': 'new' }
              }
            }
          }
        }
        """;

    public const string OpenApi30 = """
        {
          'openapi': '3.0.3', 'info': { 'title': 't', 'version': '1' },
          'servers': [ { 'url': '/v1' } ],
          'paths': {
            '/orders/{id}': {
              'parameters': [ { 'in': 'path', 'name': 'id', 'required': true, 'schema': { 'type': 'integer', 'format': 'int32', 'minimum': 1 } } ],
              'get': {
                'operationId': 'GetOrder',
                'parameters': [
                  { 'in': 'query', 'name': 'tags', 'schema': { 'type': 'array', 'items': { 'type': 'string' } } },
                  { 'in': 'header', 'name': 'trace', 'schema': { 'type': 'string' } }
                ],
                'responses': {
                  '200': {
                    'description': 'ok',
                    'content': { 'application/json': {
                      'schema': { '$ref': '#/components/schemas/Order' },
                      'example': { 'id': 'a-1', 'state': 'new', '$ref': 'data' }
                    } }
                  },
                  '404': { 'description': 'missing' }
                }
              }
            },
            '/orders': {
              'post': {
                'operationId': 'CreateOrder',
                'requestBody': { 'required': true, 'content': { 'application/json': { 'schema': { '$ref': '#/components/schemas/Order' } } } },
                'responses': { '201': { 'description': 'created' } }
              }
            }
          },
          'components': { 'schemas': {
            'Order': {
              'type': 'object', 'required': [ 'id' ],
              'properties': {
                'id': { 'type': 'string', 'readOnly': true, 'example': 'a-1' },
                'note': { 'type': 'string', 'nullable': true },
                'quantity': { 'type': 'integer', 'minimum': 1, 'exclusiveMinimum': true },
                'state': { 'type': 'string', 'enum': [ 'new', 'done' ], 'default': 'new' }
              }
            }
          } }
        }
        """;

    public static readonly string OpenApi31 = OpenApi30
        .Replace("'3.0.3'", "'3.1.0'", StringComparison.Ordinal)
        .Replace("'type': 'string', 'nullable': true", "'type': [ 'string', 'null' ]", StringComparison.Ordinal)
        .Replace("'minimum': 1, 'exclusiveMinimum': true", "'exclusiveMinimum': 1", StringComparison.Ordinal)
        .Replace(
            "'readOnly': true, 'example': 'a-1'",
            "'readOnly': true, 'examples': [ 'a-1', 'a-2' ]",
            StringComparison.Ordinal
        );

    public static readonly string OpenApi32 = OpenApi31.Replace("'3.1.0'", "'3.2.0'", StringComparison.Ordinal);

    public static string Get(string version) =>
        Specs.Json(
            version switch
            {
                "2.0" => Swagger20,
                "3.0" => OpenApi30,
                "3.1" => OpenApi31,
                _ => OpenApi32,
            }
        );

    /// <summary>Block style YAML with the scalars as written in the JSON text.</summary>
    public static string Yaml(string json)
    {
        var text = new StringBuilder();
        Write(JsonNode.Parse(json), string.Empty, text);
        return text.ToString();
    }

    private static void Write(JsonNode? node, string indent, StringBuilder text)
    {
        var entries = node is JsonObject members
            ? members.Select(member => (Key: $"'{member.Key}':", member.Value))
            : ((JsonArray)node!).Select(item => (Key: "-", Value: item));

        foreach (var (key, value) in entries)
        {
            _ = text.Append(indent).Append(key);

            if (value is JsonObject { Count: > 0 } or JsonArray { Count: > 0 })
            {
                _ = text.Append('\n');
                Write(value, indent + "  ", text);
            }
            else
            {
                _ = text.Append(' ').Append(value?.ToJsonString() ?? "null").Append('\n');
            }
        }
    }
}
