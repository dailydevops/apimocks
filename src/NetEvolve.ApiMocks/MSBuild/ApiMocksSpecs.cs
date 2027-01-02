// MSBuild compiles this file on first use (RoslynCodeTaskFactory), so it only uses netstandard2.0 APIs.
#nullable enable
namespace NetEvolve.ApiMocks;

// The tests compile this file for net11.0, where these rules ask for overloads which netstandard2.0 does not have.
#pragma warning disable CA1307, CA1835, CA1850, CA1865, CA1872, CA2016

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Build.Framework;

/// <summary>
/// Loads the definitions given as URL into <c>specs/</c> (<see cref="Update"/>) or, without any network access,
/// checks the checked-in copies against <c>specs/apimocks.lock.json</c>.
/// </summary>
/// <remarks>
/// URLs and responses are untrusted. Query strings may carry secrets: they are sent, but never logged, and the lock
/// file only holds the URL without them plus a SHA-256 of the whole URL to notice changes.
/// </remarks>
public sealed class ApiMocksSpecs : Microsoft.Build.Utilities.Task
{
    private const int MaxRedirects = 5;

    [Required]
    public string ProjectDirectory { get; set; } = "";

#pragma warning disable CA1819 // MSBuild binds item lists to array properties only.
    /// <summary>The <c>ApiMocksSpec</c> items whose identity is a URL.</summary>
    public ITaskItem[] Specs { get; set; } = Array.Empty<ITaskItem>();
#pragma warning restore CA1819

    public bool Update { get; set; }

    /// <summary>
    /// Loads only what the lock file describes: other content is an error, and the lock file is not written.
    /// </summary>
    public bool Locked { get; set; }

    /// <summary>Restricts an update to the definition with this name.</summary>
    public string Only { get; set; } = "";

    /// <summary>Folder of the generator, its loader decides whether a response is a definition.</summary>
    [Required]
    public string GeneratorFolder { get; set; } = "";

    public long MaxBytes { get; set; } = 50 * 1024 * 1024;

    /// <summary>Limit for one definition, including redirects and the body.</summary>
    public int TimeoutSeconds { get; set; } = 100;

    [Output]
    public bool Warned { get; set; }

    private Type? _loader;

    private string Folder => Path.Combine(ProjectDirectory, "specs");

    private string LockPath => Path.Combine(Folder, "apimocks.lock.json");

    public override bool Execute()
    {
        JsonObject entries;

        try
        {
            entries = ReadLock();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or IOException)
        {
            Error("NAM1009", "specs/apimocks.lock.json cannot be read, fix or delete it: " + exception.Message);
            return false;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var definitions = new List<(string Name, string Url, Uri Address)>();

        foreach (var item in Specs)
        {
            var name = item.GetMetadata("Name");
            var url = item.ItemSpec;

            // The name becomes a file name, so it must not contain anything which leaves the folder.
            if (!Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z0-9_]*\z") || !names.Add(name))
            {
                Error(
                    "NAM1007",
                    "An ApiMocksSpec with a URL needs a unique 'Name' made of letters, digits and '_', not '"
                        + name
                        + "'."
                );
            }
            else if (!Uri.TryCreate(url, UriKind.Absolute, out var address))
            {
                Error("NAM1007", "ApiMocksSpec '" + name + "' is not a valid URL.");
            }
            else if (Rejection(address, null) is { } reason)
            {
                Error("NAM1007", "ApiMocksSpec '" + name + "' is rejected: " + reason);
            }
            else
            {
                definitions.Add((name, url, address));
            }
        }

        if (!Log.HasLoggedErrors)
        {
            if (!Update)
            {
                definitions.ForEach(definition => Verify(definition.Name, definition.Url, entries));
            }
            else if (Only.Length > 0 && !names.Contains(Only))
            {
                Error("NAM1007", "No ApiMocksSpec with a URL is named '" + Only + "'.");
            }
            else
            {
                foreach (var (name, url, address) in definitions)
                {
                    if (Only.Length == 0 || string.Equals(Only, name, StringComparison.OrdinalIgnoreCase))
                    {
                        Load(name, url, address, entries);
                    }
                }
            }
        }

        return !Log.HasLoggedErrors;
    }

    /// <summary>Why a URL must not be requested, or <see langword="null"/>. The text never repeats the URL.</summary>
    internal static string? Rejection(Uri target, Uri? from)
    {
        if (target.UserInfo.Length > 0)
        {
            return "URLs with user name or password are not allowed, download the definition and include the file.";
        }

        if (target.Scheme == Uri.UriSchemeHttps)
        {
            return null;
        }

        if (target.Scheme != Uri.UriSchemeHttp || !target.IsLoopback)
        {
            return "only https is allowed, http only for localhost.";
        }

        return from?.Scheme == Uri.UriSchemeHttps ? "https must not redirect to http." : null;
    }

    private void Verify(string name, string url, JsonObject entries)
    {
        var command = "Run 'dotnet build -t:UpdateApiMocksSpecs -p:Spec=" + name + "'.";
        var entry = entries[name] as JsonObject;
        var file = Text(entry, "file");

        // The lock file is input as well, only the two expected file names are read.
        if (
            (file != name + ".json" && file != name + ".yaml")
            || Text(entry, "urlSha256") != Sha256(Encoding.UTF8.GetBytes(url))
            || !File.Exists(Path.Combine(Folder, file))
        )
        {
            Error("NAM1005", "The copy of ApiMocksSpec '" + name + "' is missing or its URL changed. " + command);
        }
        else if (Text(entry, "sha256") != ContentHash(File.ReadAllBytes(Path.Combine(Folder, file))))
        {
            Warned = true;
            Log.LogWarning(
                null,
                "NAM1006",
                null,
                null,
                0,
                0,
                0,
                0,
                "specs/" + file + " was edited after it was loaded, the next update overwrites it. " + command
            );
        }
    }

    private void Load(string name, string url, Uri address, JsonObject entries)
    {
        var locked = entries[name] as JsonObject;

        if (Locked && Text(locked, "urlSha256") != Sha256(Encoding.UTF8.GetBytes(url)))
        {
            Error(
                "NAM1011",
                "ApiMocksSpec '"
                    + name
                    + "' is not in specs/apimocks.lock.json with this URL, load it with "
                    + "UpdateApiMocksSpecs."
            );
            return;
        }

        try
        {
            var (content, etag) = Download(address, Condition(name, url, entries));

            if (content is null)
            {
                Log.LogMessage(MessageImportance.High, "{0}: the server reports no change.", name);
                return;
            }

            var extension = Validate(content);
            var file = name + extension;
            var hash = ContentHash(content);

            if (Locked && (hash != Text(locked, "sha256") || file != Text(locked, "file")))
            {
                Error(
                    "NAM1011",
                    "ApiMocksSpec '"
                        + name
                        + "' changed on the server, specs/apimocks.lock.json has another "
                        + "checksum. Nothing was written."
                );
                return;
            }

            var path = Path.Combine(Folder, file);
            _ = Directory.CreateDirectory(Folder);

            if (!File.Exists(path) || ContentHash(File.ReadAllBytes(path)) != hash)
            {
                Replace(path, content);
            }

            if (Locked)
            {
                Log.LogMessage(MessageImportance.High, "{0}: specs/{1} matches the lock file.", name, file);
                return;
            }

            // The format changed: the old copy would be a second definition with the same name. Only a file which an
            // update has created is deleted.
            var previous = Text(entries[name] as JsonObject, "file");

            if (previous != file && (previous == name + ".json" || previous == name + ".yaml"))
            {
                File.Delete(Path.Combine(Folder, previous));
            }

            var entry = new JsonObject
            {
                ["url"] = address.GetComponents(
                    UriComponents.SchemeAndServer | UriComponents.Path,
                    UriFormat.UriEscaped
                ),
                ["urlSha256"] = Sha256(Encoding.UTF8.GetBytes(url)),
                ["file"] = file,
                ["sha256"] = hash,
            };

            if (etag is not null)
            {
                entry["etag"] = etag;
            }

            entries[name] = entry;
            WriteLock(entries);
            Log.LogMessage(MessageImportance.High, "{0}: specs/{1} is up to date.", name, file);
        }
        catch (OperationCanceledException)
        {
            Fail("no complete response within " + TimeoutSeconds + " seconds.");
        }
#pragma warning disable CA1031 // Whatever goes wrong, the old copy stays and the build reports it.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception.GetBaseException().Message);
        }

        void Fail(string reason) =>
            Error("NAM1008", "ApiMocksSpec '" + name + "' was not updated, an existing copy is kept: " + reason);
    }

    /// <summary>The stored <c>ETag</c>, only if the copy it belongs to is still there and unchanged.</summary>
    private EntityTagHeaderValue? Condition(string name, string url, JsonObject entries)
    {
        var entry = entries[name] as JsonObject;
        var file = Text(entry, "file");

        return
            (file == name + ".json" || file == name + ".yaml")
            && Text(entry, "urlSha256") == Sha256(Encoding.UTF8.GetBytes(url))
            && File.Exists(Path.Combine(Folder, file))
            && Text(entry, "sha256") == ContentHash(File.ReadAllBytes(Path.Combine(Folder, file)))
            && EntityTagHeaderValue.TryParse(Text(entry, "etag"), out var etag)
            ? etag
            : null;
    }

    private (byte[]? Content, string? ETag) Download(Uri address, EntityTagHeaderValue? condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds));
        var token = timeout.Token;
#pragma warning disable VSTHRD002 // MSBuild tasks are synchronous, Task.Run leaves no context to deadlock on.
        return System
            .Threading.Tasks.Task.Run(() => DownloadAsync(address, condition, token), token)
            .GetAwaiter()
            .GetResult();
#pragma warning restore VSTHRD002
    }

    private async System.Threading.Tasks.Task<(byte[]?, string?)> DownloadAsync(
        Uri address,
        EntityTagHeaderValue? condition,
        CancellationToken token
    )
    {
        for (var redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            token.ThrowIfCancellationRequested();

            // Redirects are followed here, so that every target is checked. A proxy would see local requests.
            using var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                CheckCertificateRevocationList = true,
                UseCookies = false,
                UseProxy = !address.IsLoopback,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            using var client = new HttpClient(handler);
            using var request = new HttpRequestMessage(HttpMethod.Get, address);

            if (condition is not null)
            {
                request.Headers.IfNoneMatch.Add(condition);
            }

            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            var status = (int)response.StatusCode;

            if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                var target = new Uri(address, location);

                if (Rejection(target, address) is { } reason)
                {
                    throw new InvalidOperationException("the redirect is rejected: " + reason);
                }

                address = target;
                continue;
            }

            if (status == 304 && condition is not null)
            {
                return (null, null);
            }

            if (status != 200)
            {
                throw new InvalidOperationException("the server answered with status " + status + ".");
            }

            using var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            // Reading does not observe the token on every platform, closing the stream always ends it.
            using var abort = token.Register(body.Dispose);
            using var content = new MemoryStream();
            var buffer = new byte[81920];
            int read;

            try
            {
                while ((read = await body.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
                {
                    if (content.Length + read > MaxBytes)
                    {
                        throw new InvalidOperationException(
                            "the response exceeds the limit of " + MaxBytes + " bytes."
                        );
                    }

                    await content.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                }
            }
            catch (Exception exception)
                when (token.IsCancellationRequested && exception is not OperationCanceledException)
            {
                throw new OperationCanceledException(token);
            }

            token.ThrowIfCancellationRequested();

            return (content.ToArray(), response.Headers.ETag?.ToString());
        }

        throw new InvalidOperationException("more than " + MaxRedirects + " redirects.");
    }

    /// <summary>Returns the file extension of a definition which the generator can read.</summary>
    private string Validate(byte[] content)
    {
        var text = Encoding.UTF8.GetString(content).TrimStart('\uFEFF');
        var extension = text.TrimStart().StartsWith("{", StringComparison.Ordinal) ? ".json" : ".yaml";

        // The loader is internal to the generator, which ships in this package. Reading with another parser would
        // accept or reject other definitions than the build does.
        _loader ??= LoadGenerator().GetType("NetEvolve.ApiMocks.OpenApiLoader", throwOnError: true)!;
        var definition = _loader
            .GetMethod("Load", new[] { typeof(string), typeof(string) })!
            .Invoke(null, new object[] { "definition" + extension, text })!;
        var type = definition.GetType();

        if (!(bool)type.GetProperty("HasErrors")!.GetValue(definition)!)
        {
            return extension;
        }

        var found = ((IEnumerable)type.GetProperty("Diagnostics")!.GetValue(definition)!).Cast<object>();

        throw new InvalidOperationException(
            "the response is not a usable OpenAPI definition: " + string.Join("; ", found.Take(3))
        );
    }

    /// <summary>
    /// Loads the generator and its parser into a load context of their own. The MSBuild process may hold other
    /// versions of them, and its handler for references of inline tasks would load the parser twice.
    /// </summary>
    private Assembly LoadGenerator()
    {
        var folder = Path.GetFullPath(GeneratorFolder);
        // netstandard2.0 does not know the type, and .NET Framework (Visual Studio) does not have it.
        var type = Type.GetType("System.Runtime.Loader.AssemblyLoadContext, System.Runtime.Loader");
        Func<string, Assembly> load = Assembly.LoadFrom;

        if (type is not null)
        {
            var context = Activator.CreateInstance(type, "NetEvolve.ApiMocks", false);
            var method = type.GetMethod("LoadFromAssemblyPath")!;
            load = (Func<string, Assembly>)Delegate.CreateDelegate(typeof(Func<string, Assembly>), context, method);
        }

        // Dependencies first: what the context already has wins over the process.
        foreach (var name in new[] { "SharpYaml", "Microsoft.OpenApi", "Microsoft.OpenApi.YamlReader" })
        {
            _ = load(Path.Combine(folder, name + ".dll"));
        }

        return load(Path.Combine(folder, "NetEvolve.ApiMocks.dll"));
    }

    private JsonObject ReadLock()
    {
        if (!File.Exists(LockPath))
        {
            return new JsonObject();
        }

        return JsonNode.Parse(File.ReadAllText(LockPath))?["specs"] is JsonObject specs
            ? (JsonObject)JsonNode.Parse(specs.ToJsonString())!
            : throw new InvalidOperationException("'specs' is missing.");
    }

    private void WriteLock(JsonObject entries)
    {
        // Sorted and with LF, so that the file only changes where a definition changed.
        var specs = new JsonObject();

        foreach (var entry in entries.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToList())
        {
            specs[entry.Key] = JsonNode.Parse(entry.Value!.ToJsonString());
        }

        var text = new JsonObject { ["version"] = 1, ["specs"] = specs }.ToJsonString(
            new JsonSerializerOptions { WriteIndented = true }
        );
        Replace(LockPath, Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n") + "\n"));
    }

    /// <summary>Writes next to the target and renames, an interrupted write never leaves a partial file.</summary>
    private static void Replace(string path, byte[] content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            File.WriteAllBytes(temporary, content);

            if (File.Exists(path))
            {
                File.Replace(temporary, path, null);
            }
            else
            {
                File.Move(temporary, path);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static string Text(JsonObject? entry, string property) =>
        entry?[property] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    /// <summary>Git may convert line endings on checkout, which is not an edit.</summary>
    private static string ContentHash(byte[] content)
    {
        var normalized = new List<byte>(content.Length);

        for (var index = 0; index < content.Length; index++)
        {
            if (content[index] != '\r' || index + 1 == content.Length || content[index + 1] != '\n')
            {
                normalized.Add(content[index]);
            }
        }

        return Sha256(normalized.ToArray());
    }

    private static string Sha256(byte[] content)
    {
        using var sha = SHA256.Create();

        return string.Concat(
            sha.ComputeHash(content).Select(value => value.ToString("x2", CultureInfo.InvariantCulture))
        );
    }

    private void Error(string code, string message) => Log.LogError(null, code, null, null, 0, 0, 0, 0, "{0}", message);
}
