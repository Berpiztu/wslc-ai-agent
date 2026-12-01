namespace Berpiztu.SshTunnels;

/// <summary>
/// The plugin's page and its API, plain middleware on two paths of their own,
/// behind whatever login the host puts in front:
/// <list type="bullet">
/// <item><c>GET /plugins/ssh-tunnels</c>: the page (a path outside <c>/api</c>, so a
/// browser that is not signed in is sent to the sign-in screen and back).</item>
/// <item><c>GET /api/v1/plugins/ssh-tunnels/state</c>: every tunnel and the last events.</item>
/// <item><c>GET /api/v1/plugins/ssh-tunnels/tunnels</c>: every tunnel as written, the config Save JSON downloads.</item>
/// <item><c>GET /api/v1/plugins/ssh-tunnels/events[?tunnel=name]</c>: every event kept, oldest first, as a text file to download.</item>
/// <item><c>PUT /api/v1/plugins/ssh-tunnels/tunnels</c>: every tunnel replaced by the body's list, the config Load JSON uploads; all of it right or nothing kept.</item>
/// <item><c>PUT /api/v1/plugins/ssh-tunnels/tunnels/{name}</c>: a tunnel written (body: <see cref="Tunnel"/>, its name may change it).</item>
/// <item><c>DELETE /api/v1/plugins/ssh-tunnels/tunnels/{name}</c>: removed, its ssh ended.</item>
/// <item><c>POST /api/v1/plugins/ssh-tunnels/tunnels/{name}/restart</c>: its ssh started again now.</item>
/// </list>
/// </summary>
internal sealed class Endpoints : IStartupFilter
{
    public const string Page = "/plugins/ssh-tunnels";
    public const string Api = "/api/v1/plugins/ssh-tunnels";

    /// <summary>The events the page shows: the newest.</summary>
    private const int ShownEvents = 300;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Map(Page, branch => branch.Run(PageAsync));
        app.Map(Api, branch => branch.Run(ApiAsync));
        next(app);
    };

    private static async Task PageAsync(HttpContext http)
    {
        if (!HttpMethods.IsGet(http.Request.Method))
        {
            http.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        await using var page = typeof(Endpoints).Assembly.GetManifestResourceStream("page.html")!;
        http.Response.ContentType = "text/html; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        await page.CopyToAsync(http.Response.Body, http.RequestAborted);
    }

    private static async Task ApiAsync(HttpContext http)
    {
        var supervisor = http.RequestServices.GetRequiredService<TunnelSupervisor>();
        var store = http.RequestServices.GetRequiredService<TunnelStore>();
        var parts = (http.Request.Path.Value ?? "").Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        var method = http.Request.Method;
        switch (parts)
        {
            case ["state"] when HttpMethods.IsGet(method):
                await Results.Json(new { tunnels = supervisor.Status(), events = http.RequestServices.GetRequiredService<TunnelEvents>().Newest(ShownEvents) }, Json).ExecuteAsync(http);
                return;

            case ["tunnels"] when HttpMethods.IsGet(method):
                await Results.Json(store.All(), Json).ExecuteAsync(http);
                return;

            case ["events"] when HttpMethods.IsGet(method):
                await EventsLogAsync(http);
                return;

            case ["tunnels"] when HttpMethods.IsPut(method):
                List<Tunnel>? loaded;
                try
                {
                    loaded = await JsonSerializer.DeserializeAsync<List<Tunnel>>(http.Request.Body, Json, http.RequestAborted);
                }
                catch (JsonException error)
                {
                    await Problem(http, StatusCodes.Status400BadRequest, $"Not a list of tunnels: {error.Message}");
                    return;
                }

                var wrong = Wrong(loaded);
                if (wrong is not null)
                {
                    await Problem(http, StatusCodes.Status400BadRequest, wrong);
                    return;
                }

                store.ReplaceAll(loaded!);
                await supervisor.ApplyAsync();
                await Results.Json(supervisor.Status(), Json).ExecuteAsync(http);
                return;

            case ["tunnels", var name] when HttpMethods.IsPut(method):
                var tunnel = await JsonSerializer.DeserializeAsync<Tunnel>(http.Request.Body, Json, http.RequestAborted);
                var invalid = tunnel is null ? "No tunnel in the body." : tunnel.Invalid();
                if (tunnel is null || invalid is not null)
                {
                    await Problem(http, StatusCodes.Status400BadRequest, invalid!);
                    return;
                }

                if (!TunnelStore.Same(name, tunnel.Name) && store.All().Any(kept => TunnelStore.Same(kept.Name, tunnel.Name)))
                {
                    await Problem(http, StatusCodes.Status409Conflict, $"A tunnel is called {tunnel.Name} already.");
                    return;
                }

                store.Put(tunnel, name);
                await supervisor.ApplyAsync();
                await Results.Json(supervisor.Status(), Json).ExecuteAsync(http);
                return;

            case ["tunnels", var name] when HttpMethods.IsDelete(method):
                if (!store.Remove(name))
                {
                    await Problem(http, StatusCodes.Status404NotFound, $"No tunnel {name}.");
                    return;
                }

                await supervisor.ApplyAsync();
                await Results.Json(supervisor.Status(), Json).ExecuteAsync(http);
                return;

            case ["tunnels", var name, "restart"] when HttpMethods.IsPost(method):
                if (!await supervisor.RestartAsync(name))
                {
                    await Problem(http, StatusCodes.Status409Conflict, $"{name} is not running: switch it on first.");
                    return;
                }

                await Results.Json(supervisor.Status(), Json).ExecuteAsync(http);
                return;

            default:
                await Problem(http, StatusCodes.Status404NotFound, $"No such call: {method} {Api}/{string.Join('/', parts)}.");
                return;
        }
    }

    /// <summary>
    /// Every event kept, oldest first, as a text file to download: of the tunnel
    /// <c>?tunnel=</c> names, or of all. One line an event, its fields split by tabs.
    /// </summary>
    private static async Task EventsLogAsync(HttpContext http)
    {
        var tunnel = http.Request.Query["tunnel"].FirstOrDefault();
        tunnel = string.IsNullOrWhiteSpace(tunnel) ? null : tunnel;
        var events = http.RequestServices.GetRequiredService<TunnelEvents>().Newest(int.MaxValue, tunnel).Reverse();
        var lines = events.Select(happened => string.Join('\t', happened.At.ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture),
            happened.Tunnel, happened.Kind, happened.Seconds?.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            happened.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", happened.Reason ?? ""));
        var file = $"ssh-tunnels-events{(tunnel is null ? "" : "-" + string.Concat(tunnel.Split(Path.GetInvalidFileNameChars())).Replace(' ', '-'))}-{DateTime.Now:yyyyMMdd-HHmmss}.log";
        http.Response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition { FileName = file }.ToString();
        http.Response.Headers.CacheControl = "no-store";
        http.Response.ContentType = "text/plain; charset=utf-8";
        await http.Response.WriteAsync(string.Join("\r\n", lines.Prepend("When\tTunnel\tWhat\tRan (s)\tExit\tWhy")) + "\r\n", http.RequestAborted);
    }

    /// <summary>Why a loaded config cannot replace the tunnels, naming the tunnel at fault; null when it can. Nothing is kept unless all of it is right.</summary>
    private static string? Wrong(List<Tunnel>? tunnels)
    {
        if (tunnels is null)
        {
            return "No tunnels in the file: it is a JSON list, as Save JSON writes it.";
        }

        for (var i = 0; i < tunnels.Count; i++)
        {
            var tunnel = tunnels[i];
            if (tunnel?.Name is null || tunnel.Destination is null || tunnel.Forward is null)
            {
                return $"Tunnel {i + 1} of the file lacks its name, destination or forward.";
            }

            if (tunnel.Invalid() is { } invalid)
            {
                return $"{tunnel.Name}: {invalid}";
            }

            if (tunnels.Take(i).Any(earlier => TunnelStore.Same(earlier.Name, tunnel.Name)))
            {
                return $"Two tunnels are called {tunnel.Name}.";
            }
        }

        return null;
    }

    private static Task Problem(HttpContext http, int status, string detail) =>
        Results.Problem(statusCode: status, detail: detail).ExecuteAsync(http);
}
