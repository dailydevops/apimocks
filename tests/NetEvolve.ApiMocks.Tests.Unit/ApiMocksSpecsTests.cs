namespace NetEvolve.ApiMocks.Tests.Unit;

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Task = System.Threading.Tasks.Task;

public sealed class ApiMocksSpecsTests : IAsyncDisposable
{
    private const string Json =
        """{"openapi":"3.0.3","info":{"title":"T","version":"1"},"paths":{"/a":{"get":{"responses":{"200":{"description":"ok"}}}}}}""";
    private const string Yaml =
        "openapi: 3.0.3\ninfo: { title: T, version: '1' }\npaths:\n  /a:\n    get: { responses: { '200': { description: ok } } }\n";

    private readonly string _project = Directory.CreateTempSubdirectory("apimocks").FullName;
    private WebApplication? _server;
    private RequestDelegate _respond = context => context.Response.WriteAsync(Json);
    private string _address = "";
    private int _requests;

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        Directory.Delete(_project, recursive: true);
    }

    [Before(Test)]
    public async Task Start(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var builder = WebApplication.CreateSlimBuilder();
        _ = builder.WebHost.UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        _server.Run(context =>
        {
            _requests++;
            return _respond(context);
        });
        await _server.StartAsync(cancellationToken: cancellationToken);
        _address = _server.Urls.First();
    }

    private void Serve(RequestDelegate respond) => _respond = respond;

    private string Copy(string name) => Path.Combine(_project, "specs", name);

    private string Lock => File.ReadAllText(Copy("apimocks.lock.json"));

    private (bool Success, Engine Log, ApiMocksSpecs Task) Run(
        bool update,
        string? url = null,
        string name = "Payments",
        Action<ApiMocksSpecs>? configure = null
    )
    {
        var engine = new Engine();
        var item = new TaskItem(url ?? _address + "/openapi.json");
        item.SetMetadata("Name", name);
        var task = new ApiMocksSpecs
        {
            BuildEngine = engine,
            ProjectDirectory = _project,
            Specs = [item],
            Update = update,
            GeneratorFolder = AppContext.BaseDirectory,
        };
        configure?.Invoke(task);

        return (task.Execute(), engine, task);
    }

    [Test]
    public async Task Update_stores_copy_and_lock_and_the_build_accepts_them_offline(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        Serve(context =>
        {
            context.Response.Headers.ETag = "\"v1\"";
            return context.Response.WriteAsync(Json);
        });

        var update = Run(update: true);
        var requests = _requests;
        var build = Run(update: false);

        _ = await Assert.That(update.Log.Errors).IsEqualTo("");
        _ = await Assert
            .That(await File.ReadAllTextAsync(Copy("Payments.json"), cancellationToken: cancellationToken))
            .IsEqualTo(Json);
        _ = await Assert.That(Lock).Contains("\"sha256\"").And.Contains("v1").And.Contains(_address + "/openapi.json");
        _ = await Assert.That(build.Success && !build.Task.Warned).IsTrue();
        _ = await Assert.That(_requests).IsEqualTo(requests);
    }

    [Test]
    public async Task Restore_accepts_only_the_content_of_the_lock_file()
    {
        _ = Run(update: true);
        var locked = Lock;
        File.Delete(Copy("Payments.json"));

        var same = Run(update: true, configure: task => task.Locked = true);

        _ = await Assert.That(same.Log.Errors).IsEqualTo("");
        _ = await Assert.That(File.Exists(Copy("Payments.json"))).IsTrue();

        File.Delete(Copy("Payments.json"));
        Serve(context => context.Response.WriteAsync(Yaml));
        var changed = Run(update: true, configure: task => task.Locked = true);

        _ = await Assert.That(changed.Log.Errors).Contains("changed on the server");
        _ = await Assert.That(File.Exists(Copy("Payments.json")) || File.Exists(Copy("Payments.yaml"))).IsFalse();
        _ = await Assert.That(Lock).IsEqualTo(locked);
    }

    [Test]
    public async Task Restore_needs_the_definition_in_the_lock_file()
    {
        var restore = Run(update: true, configure: task => task.Locked = true);

        _ = await Assert.That(restore.Log.Errors).Contains("is not in specs/apimocks.lock.json");
        _ = await Assert.That(_requests).IsEqualTo(0);
    }

    [Test]
    public async Task Yaml_is_stored_as_yaml_and_replaces_a_json_copy()
    {
        _ = Run(update: true);
        Serve(context => context.Response.WriteAsync(Yaml));

        var update = Run(update: true);

        _ = await Assert.That(update.Log.Errors).IsEqualTo("");
        _ = await Assert.That(File.Exists(Copy("Payments.yaml"))).IsTrue();
        _ = await Assert.That(File.Exists(Copy("Payments.json"))).IsFalse();
    }

    [Test]
    public async Task A_file_which_the_update_did_not_create_is_not_deleted(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = Directory.CreateDirectory(Path.Combine(_project, "specs"));
        await File.WriteAllTextAsync(Copy("Payments.yaml"), "handwritten", cancellationToken: cancellationToken);

        _ = Run(update: true);

        _ = await Assert.That(File.Exists(Copy("Payments.yaml"))).IsTrue();
    }

    [Test]
    [Arguments(
        """{"swagger":"2.0","info":{"title":"T","version":"1"},"host":"api.example.com","paths":{"/a":{"get":{"responses":{"200":{"description":"ok"}}}}}}"""
    )]
    [Arguments(
        """{"openapi":"3.1.0","info":{"title":"T","version":"1"},"paths":{"/a":{"get":{"responses":{"200":{"description":"ok"}}}}}}"""
    )]
    public async Task Every_version_the_generator_reads_is_accepted(string definition)
    {
        Serve(context => context.Response.WriteAsync(definition));

        var update = Run(update: true);

        _ = await Assert.That(update.Log.Errors).IsEqualTo("");
    }

    /// <summary>
    /// This process has the parser loaded, like an MSBuild node may have any version of it. The task has to use the
    /// one of its own package.
    /// </summary>
    [Test]
    public async Task Parser_of_the_package_is_used_even_if_one_is_already_loaded()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_project, "analyzers")).FullName;

        foreach (
            var file in new[] { "NetEvolve.ApiMocks", "Microsoft.OpenApi", "Microsoft.OpenApi.YamlReader", "SharpYaml" }
        )
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, file + ".dll"), Path.Combine(folder, file + ".dll"));
        }

        Serve(context => context.Response.WriteAsync(Yaml));

        var update = Run(update: true, configure: task => task.GeneratorFolder = folder);
        var loaded = AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && assembly.Location.StartsWith(folder, StringComparison.Ordinal))
            .Select(assembly => assembly.GetName().Name)
            .Order(StringComparer.Ordinal);

        _ = await Assert.That(update.Log.Errors).IsEqualTo("");
        _ = await Assert
            .That(string.Join(",", loaded))
            .IsEqualTo("Microsoft.OpenApi,Microsoft.OpenApi.YamlReader,NetEvolve.ApiMocks,SharpYaml");
    }

    [Test]
    public async Task Unchanged_content_leaves_the_copy_untouched()
    {
        _ = Run(update: true);
        var past = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Copy("Payments.json"), past);

        _ = Run(update: true);

        _ = await Assert.That(File.GetLastWriteTimeUtc(Copy("Payments.json"))).IsEqualTo(past);
    }

    [Test]
    public async Task Stored_etag_is_sent_and_304_keeps_the_copy(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var conditions = new List<string>();
        Serve(context =>
        {
            conditions.Add(context.Request.Headers.IfNoneMatch.ToString());
            context.Response.Headers.ETag = "W/\"v1\"";

            if (context.Request.Headers.IfNoneMatch.Count > 0)
            {
                context.Response.StatusCode = 304;
                return Task.CompletedTask;
            }

            return context.Response.WriteAsync(Json);
        });

        _ = Run(update: true);
        var before = Lock;
        var second = Run(update: true);

        _ = await Assert.That(second.Log.Errors).IsEqualTo("");
        _ = await Assert.That(string.Join("|", conditions)).IsEqualTo("|W/\"v1\"");
        _ = await Assert
            .That(await File.ReadAllTextAsync(Copy("Payments.json"), cancellationToken: cancellationToken))
            .IsEqualTo(Json);
        _ = await Assert.That(Lock).IsEqualTo(before);

        // An edited or missing copy, or another URL, has to be loaded again.
        await File.AppendAllTextAsync(Copy("Payments.json"), " ", cancellationToken: cancellationToken);
        _ = Run(update: true);
        File.Delete(Copy("Payments.json"));
        _ = Run(update: true);
        _ = Run(update: true, url: _address + "/v2/openapi.json");

        _ = await Assert.That(string.Join("|", conditions.Skip(2))).IsEqualTo("||");
        _ = await Assert
            .That(await File.ReadAllTextAsync(Copy("Payments.json"), cancellationToken: cancellationToken))
            .IsEqualTo(Json);
    }

    [Test]
    public async Task A_304_without_condition_fails()
    {
        Serve(context =>
        {
            context.Response.StatusCode = 304;
            return Task.CompletedTask;
        });

        var update = Run(update: true);

        _ = await Assert.That(update.Log.Errors).Contains("304");
    }

    [Test]
    [Arguments("<html>not found</html>")]
    [Arguments("{\"openapi\":\"3.0.3\",\"info\":{\"title\":\"T\"")]
    [Arguments("{\"name\":\"something else\"}")]
    [Arguments("")]
    public async Task Invalid_download_keeps_the_old_copy(string body, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = Run(update: true);
        var before = Lock;
        Serve(context => context.Response.WriteAsync(body));

        var update = Run(update: true);

        _ = await Assert.That(update.Success).IsFalse();
        _ = await Assert.That(update.Log.Errors).Contains("NAM1008");
        _ = await Assert
            .That(await File.ReadAllTextAsync(Copy("Payments.json"), cancellationToken: cancellationToken))
            .IsEqualTo(Json);
        _ = await Assert.That(Lock).IsEqualTo(before);
        _ = await Assert.That(Directory.GetFiles(Path.Combine(_project, "specs")).Length).IsEqualTo(2);
    }

    [Test]
    public async Task Error_status_fails()
    {
        Serve(context =>
        {
            context.Response.StatusCode = 401;
            return context.Response.WriteAsync(Json);
        });

        var update = Run(update: true);

        _ = await Assert.That(update.Log.Errors).Contains("401");
        _ = await Assert.That(File.Exists(Copy("Payments.json"))).IsFalse();
    }

    [Test]
    public async Task Missing_copy_and_changed_url_fail_the_build_and_name_the_command()
    {
        var missing = Run(update: false);
        _ = Run(update: true);
        var changed = Run(update: false, url: _address + "/v2/openapi.json");
        File.Delete(Copy("Payments.json"));
        var deleted = Run(update: false);

        foreach (var run in new[] { missing, changed, deleted })
        {
            _ = await Assert.That(run.Success).IsFalse();
            _ = await Assert
                .That(run.Log.Errors)
                .Contains("NAM1005")
                .And.Contains("dotnet build -t:UpdateApiMocksSpecs -p:Spec=Payments");
        }
    }

    [Test]
    public async Task Edited_copy_warns_but_line_endings_do_not(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Serve(context => context.Response.WriteAsync(Yaml));
        _ = Run(update: true);
        await File.WriteAllTextAsync(
            Copy("Payments.yaml"),
            Yaml.Replace("\n", "\r\n", StringComparison.Ordinal),
            cancellationToken: cancellationToken
        );
        var checkout = Run(update: false);
        await File.AppendAllTextAsync(Copy("Payments.yaml"), "# edited\n", cancellationToken: cancellationToken);
        var edited = Run(update: false);

        _ = await Assert.That(checkout.Task.Warned).IsFalse();
        _ = await Assert.That(edited.Success && edited.Task.Warned).IsTrue();
        _ = await Assert.That(edited.Log.Warnings).Contains("NAM1006");
    }

    [Test]
    public async Task Only_loads_the_named_definition()
    {
        var other = Run(update: true, configure: task => task.Only = "Orders");

        _ = await Assert.That(other.Log.Errors).Contains("Orders");
        _ = await Assert.That(_requests).IsEqualTo(0);

        var named = Run(update: true, configure: task => task.Only = "payments");

        _ = await Assert.That(named.Success).IsTrue();
        _ = await Assert.That(_requests).IsEqualTo(1);
    }

    [Test]
    [Arguments("")]
    [Arguments("../evil")]
    [Arguments("a/b")]
    [Arguments("a\\b")]
    [Arguments("apimocks.lock")]
    [Arguments("C:evil")]
    public async Task Name_cannot_leave_the_specs_folder(string name)
    {
        var update = Run(update: true, name: name);

        _ = await Assert.That(update.Log.Errors).Contains("NAM1007");
        _ = await Assert.That(_requests).IsEqualTo(0);
    }

    [Test]
    public async Task Names_have_to_be_unique()
    {
        var first = new TaskItem(_address + "/a");
        first.SetMetadata("Name", "Payments");
        var second = new TaskItem(_address + "/b");
        second.SetMetadata("Name", "payments");

        var update = Run(update: true, configure: task => task.Specs = [first, second]);

        _ = await Assert.That(update.Log.Errors).Contains("NAM1007");
        _ = await Assert.That(_requests).IsEqualTo(0);
    }

    [Test]
    [Arguments("http://example.invalid/openapi.json")]
    [Arguments("ftp://localhost/openapi.json")]
    [Arguments("file:///etc/passwd")]
    [Arguments("http://localhost.example.invalid/openapi.json")]
    [Arguments("https://user:s3cret@example.invalid/openapi.json")]
    [Arguments("https://s3cret@example.invalid/openapi.json")]
    public async Task Unsafe_urls_are_rejected_without_echoing_secrets(string address)
    {
        var update = Run(update: true, url: address);
        var build = Run(update: false, url: address);

        foreach (var run in new[] { update, build })
        {
            _ = await Assert.That(run.Log.Errors).Contains("NAM1007").And.DoesNotContain("s3cret");
        }
    }

    [Test]
    public async Task Query_string_is_sent_but_neither_logged_nor_stored()
    {
        var query = "";
        Serve(context =>
        {
            query = context.Request.QueryString.Value!;
            return context.Response.WriteAsync(Json);
        });
        var url = _address + "/openapi.json?sig=s3cret#frag";

        var update = Run(update: true, url: url);
        var build = Run(update: false, url: url);
        var rotated = Run(update: false, url: _address + "/openapi.json?sig=other");

        _ = await Assert.That(query).IsEqualTo("?sig=s3cret");
        _ = await Assert.That(update.Log.All + build.Log.All + rotated.Log.All + Lock).DoesNotContain("s3cret");
        _ = await Assert.That(build.Success).IsTrue();
        _ = await Assert.That(rotated.Log.Errors).Contains("NAM1005");
    }

    [Test]
    public async Task Redirects_are_followed_to_allowed_targets()
    {
        Serve(context =>
        {
            if (context.Request.Path == "/openapi.json")
            {
                context.Response.Redirect("/moved.json?token=s3cret");
                return Task.CompletedTask;
            }

            return context.Response.WriteAsync(Json);
        });

        var update = Run(update: true);

        _ = await Assert.That(update.Success).IsTrue();
        _ = await Assert.That(update.Log.All + Lock).DoesNotContain("s3cret");
    }

    [Test]
    [Arguments("http://example.invalid/openapi.json?sig=s3cret")]
    [Arguments("ftp://127.0.0.1/openapi.json")]
    [Arguments("http://user:s3cret@127.0.0.1/openapi.json")]
    public async Task Redirects_to_unsafe_targets_are_rejected(string target)
    {
        Serve(context =>
        {
            context.Response.Redirect(target);
            return Task.CompletedTask;
        });

        var update = Run(update: true);

        _ = await Assert.That(update.Log.Errors).Contains("redirect").And.DoesNotContain("s3cret");
        _ = await Assert.That(_requests).IsEqualTo(1);
    }

    [Test]
    public async Task Redirect_loops_end()
    {
        Serve(context =>
        {
            context.Response.Redirect("/openapi.json");
            return Task.CompletedTask;
        });

        var update = Run(update: true);

        _ = await Assert.That(update.Success).IsFalse();
        _ = await Assert.That(_requests).IsEqualTo(6);
    }

    [Test]
    public async Task Https_does_not_redirect_to_http()
    {
        var https = new Uri("https://example.invalid/a");

        _ = await Assert.That(ApiMocksSpecs.Rejection(new("http://localhost/a"), https)).IsNotNull();
        _ = await Assert.That(ApiMocksSpecs.Rejection(new("https://example.invalid/b"), https)).IsNull();
        _ = await Assert.That(ApiMocksSpecs.Rejection(new("http://[::1]:5/a"), null)).IsNull();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Size_is_limited(bool announced)
    {
        Serve(async context =>
        {
            var body = Encoding.UTF8.GetBytes(Json);
            context.Response.ContentLength = announced ? body.Length : null;
            await context.Response.Body.WriteAsync(body);
        });

        var update = Run(update: true, configure: task => task.MaxBytes = 10);

        _ = await Assert.That(update.Log.Errors).Contains("limit");
        _ = await Assert.That(File.Exists(Copy("Payments.json"))).IsFalse();
    }

    [Test]
    public async Task Time_is_limited_also_while_the_body_arrives()
    {
        Serve(async context =>
        {
            await context.Response.WriteAsync("{");
            await context.Response.Body.FlushAsync();
            await Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted);
        });

        var update = Run(update: true, configure: task => task.TimeoutSeconds = 1);

        _ = await Assert.That(update.Log.Errors).Contains("1 seconds");
        _ = await Assert.That(File.Exists(Copy("Payments.json"))).IsFalse();
    }

    [Test]
    public async Task Broken_lock_file_fails_without_being_overwritten(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = Directory.CreateDirectory(Path.Combine(_project, "specs"));
        await File.WriteAllTextAsync(Copy("apimocks.lock.json"), "<<<<<<< HEAD", cancellationToken: cancellationToken);

        var update = Run(update: true);

        _ = await Assert.That(update.Success).IsFalse();
        _ = await Assert.That(Lock).IsEqualTo("<<<<<<< HEAD");
    }

    private sealed class Engine : IBuildEngine
    {
        private readonly List<(bool Error, string Text)> _events = [];
        private readonly List<string> _messages = [];

        public string Errors => string.Join('\n', _events.Where(e => e.Error).Select(e => e.Text));

        public string Warnings => string.Join('\n', _events.Where(e => !e.Error).Select(e => e.Text));

        public string All => Errors + Warnings + string.Join('\n', _messages);

        public bool ContinueOnError => false;
        public int LineNumberOfTaskNode => 0;
        public int ColumnNumberOfTaskNode => 0;
        public string ProjectFileOfTaskNode => "";

        public void LogErrorEvent(BuildErrorEventArgs e) => _events.Add((true, e.Code + ": " + e.Message));

        public void LogWarningEvent(BuildWarningEventArgs e) => _events.Add((false, e.Code + ": " + e.Message));

        public void LogMessageEvent(BuildMessageEventArgs e) => _messages.Add(e.Message!);

        public void LogCustomEvent(CustomBuildEventArgs e) => _messages.Add(e.Message!);

        public bool BuildProjectFile(string a, string[] b, IDictionary c, IDictionary d) => false;
    }
}
