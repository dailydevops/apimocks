namespace NetEvolve.Understudy.Tests.Unit;

/// <summary>Synthetic definitions. Single quotes are replaced by double quotes to keep them readable.</summary>
internal static class Specs
{
    public static string Document(string paths, string? schemas = null, string extra = "")
    {
        var components = schemas is null ? string.Empty : $", 'components': {{ 'schemas': {{ {schemas} }} }}";

        return Json(
            $"{{ 'openapi': '3.0.3', 'info': {{ 'title': 't', 'version': '1' }}, {extra} 'paths': {{ {paths} }}{components} }}"
        );
    }

    public static string Json(string text) => text.Replace('\'', '"');

    public static ApiDefinition Load(string paths, string? schemas = null, string extra = "") =>
        OpenApiLoader.Load("orders.json", Document(paths, schemas, extra));

    public const string Orders = """
        '/orders/{id}': {
          'parameters': [
            { 'name': 'id', 'in': 'path', 'required': true, 'schema': { 'type': 'string' } },
            { 'name': 'trace', 'in': 'header', 'schema': { 'type': 'string' } }
          ],
          'put': {
            'operationId': 'UpdateOrder',
            'parameters': [ { 'name': 'trace', 'in': 'header', 'required': true, 'schema': { 'type': 'integer' } } ],
            'requestBody': {
              'required': true,
              'content': { 'application/json': { 'schema': { '$ref': '#/components/schemas/Order' } } }
            },
            'responses': {
              '200': { '$ref': '#/components/responses/Ok' },
              'default': { 'description': 'error' }
            }
          }
        }
        """;
}
