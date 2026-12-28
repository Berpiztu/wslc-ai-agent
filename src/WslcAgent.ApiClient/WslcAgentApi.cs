using System.Net.Http.Json;
using WslcAgent.ApiClient.Contracts;

namespace WslcAgent.ApiClient;

/// <summary>
/// Typed client for <c>/api/v1</c>. Both hosts register it over an
/// <see cref="HttpClient"/> whose base address is the agent and whose
/// timeout allows an image pull.
/// </summary>
public sealed class WslcAgentApi(HttpClient http, AgentAccessToken? access = null)
{
    /// <summary>Long enough for an image pull, which the agent runs to completion before answering.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(35);

    public Task<HealthResponse?> GetHealthAsync(CancellationToken cancellationToken = default) =>
        http.GetFromJsonAsync<HealthResponse>("api/v1/health", cancellationToken);

    public Task<VersionResponse?> GetVersionAsync(CancellationToken cancellationToken = default) =>
        http.GetFromJsonAsync<VersionResponse>("api/v1/version", cancellationToken);

    // Home

    public Task<HomeOverview> GetHomeOverviewAsync(CancellationToken cancellationToken = default) =>
        GetAsync<HomeOverview>("api/v1/home", cancellationToken);

    public Task<HomeRuntime> GetHomeRuntimeAsync(CancellationToken cancellationToken = default) =>
        GetAsync<HomeRuntime>("api/v1/home/metrics/runtime", cancellationToken);

    public Task<HomeIo> GetHomeIoAsync(CancellationToken cancellationToken = default) =>
        GetAsync<HomeIo>("api/v1/home/metrics/io", cancellationToken);

    public Task<HomeDisk> GetHomeDiskAsync(CancellationToken cancellationToken = default) =>
        GetAsync<HomeDisk>("api/v1/home/metrics/disk", cancellationToken);

    /// <summary>
    /// The dashboard as the user keeps it with this agent, the client's own
    /// text, sent and read back as it was written, so an older client never
    /// loses what a newer one wrote; the shipped default when they have none yet.
    /// </summary>
    public async Task<string> GetUserDashboardV2Async(CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync("api/v1/me/dashboard-v2", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    /// <summary>The user's dashboard, kept as it is written; empty forgets it.</summary>
    public Task SetUserDashboardV2Async(string layout, CancellationToken cancellationToken = default) =>
        PutTextAsync("api/v1/me/dashboard-v2", layout, cancellationToken);

    /// <summary>The dashboard's default as the agent ships it, the client's own text; empty when none is shipped.</summary>
    public async Task<string> GetDefaultDashboardV2Async(CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync("api/v1/dashboard-v2/default", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    /// <summary>
    /// The dashboard's default, the one a user with none is given (Save as
    /// default): written back to the repository by a development agent; on an
    /// installed one, the views it changes become the agent's own default.
    /// </summary>
    public Task SetDefaultDashboardV2Async(string layout, CancellationToken cancellationToken = default) =>
        PutTextAsync("api/v1/dashboard-v2/default", layout, cancellationToken);

    /// <summary>How each kind of dashboard object is born, view by view, and whether this agent writes them back (a development build).</summary>
    public Task<ObjectDefaultsResponse> GetObjectDefaultsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<ObjectDefaultsResponse>("api/v1/dashboard/object-defaults", cancellationToken);

    /// <summary>
    /// How one kind of dashboard object is born in one view (desktop, mobile),
    /// merged into the rest: written back to its repository by a development
    /// agent, kept as its own by an installed one.
    /// </summary>
    public Task SetObjectDefaultAsync(string view, string type, string value, CancellationToken cancellationToken = default) =>
        PutTextAsync($"api/v1/dashboard/object-defaults/{Uri.EscapeDataString(view)}/{Uri.EscapeDataString(type)}", value, cancellationToken);

    /// <summary>The two shipped files, the objects' defaults and the default dashboard: shipped, loaded and waiting in the package folder.</summary>
    public Task<DashboardDefaultsStatus> GetDashboardDefaultsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<DashboardDefaultsStatus>("api/v1/dashboard/defaults", cancellationToken);

    /// <summary>What a defaults file holds, and whether this agent can load it.</summary>
    public Task<DefaultsFileInfo> InspectDefaultsFileAsync(string file, CancellationToken cancellationToken = default) =>
        PostTextAsync<DefaultsFileInfo>("api/v1/dashboard/defaults/inspect", file, cancellationToken);

    /// <summary>The objects' defaults of a file, or of the package folder's when <paramref name="file"/> is empty, used from now on.</summary>
    public Task<DashboardDefaultsStatus> LoadObjectDefaultsAsync(string file = "", CancellationToken cancellationToken = default) =>
        PostTextAsync<DashboardDefaultsStatus>("api/v1/dashboard/defaults/object-defaults", file, cancellationToken);

    /// <summary>The objects' defaults in use, as a file another agent loads.</summary>
    public async Task<string> ExportObjectDefaultsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync("api/v1/dashboard/defaults/object-defaults/export", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    /// <summary>Every change the user made to the objects' defaults on this agent dropped (the agent backs them up first).</summary>
    public Task<DashboardDefaultsStatus> ClearObjectDefaultChangesAsync(CancellationToken cancellationToken = default) =>
        DeleteAsync<DashboardDefaultsStatus>("api/v1/dashboard/defaults/object-defaults/changes", cancellationToken);

    /// <summary>Conflicts between the user's changes and a newer base settled, kind by kind.</summary>
    public Task<DashboardDefaultsStatus> SettleObjectDefaultConflictsAsync(IEnumerable<ObjectDefaultChoice> choices, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ObjectDefaultChoice[], DashboardDefaultsStatus>("api/v1/dashboard/defaults/object-defaults/conflicts", [.. choices], cancellationToken);

    /// <summary>The objects' defaults the agent ships, the base again; the user's changes stay over it.</summary>
    public Task<DashboardDefaultsStatus> ResetObjectDefaultsAsync(CancellationToken cancellationToken = default) =>
        DeleteAsync<DashboardDefaultsStatus>("api/v1/dashboard/defaults/object-defaults", cancellationToken);

    /// <summary>
    /// The views named of a dashboard file, or of the package folder's when
    /// <paramref name="file"/> is empty, in place of the user's same views; the
    /// agent backs the dashboard up first.
    /// </summary>
    public Task<DashboardDefaultsStatus> ImportUserDashboardV2Async(IEnumerable<string> views, string file = "", CancellationToken cancellationToken = default) =>
        PostTextAsync<DashboardDefaultsStatus>($"api/v1/me/dashboard-v2/import?views={Escape(string.Join(',', views))}", file, cancellationToken);

    /// <summary>The views named of the user's dashboard put back to the default the agent has, after a backup.</summary>
    public Task<DashboardDefaultsStatus> ResetUserDashboardV2ViewsAsync(IEnumerable<string> views, CancellationToken cancellationToken = default) =>
        PostTextAsync<DashboardDefaultsStatus>($"api/v1/me/dashboard-v2/reset?views={Escape(string.Join(',', views))}", "", cancellationToken);

    /// <summary>Every state the user's dashboard was saved in, with its origin and revision (v2.3), the newest first.</summary>
    public Task<IReadOnlyList<DashboardRevision>> GetUserDashboardV2HistoryAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<DashboardRevision>>("api/v1/me/dashboard-v2/history", cancellationToken);

    /// <summary>A state the user's dashboard was saved in brought back, as it was.</summary>
    public Task<DashboardDefaultsStatus> RestoreUserDashboardV2RevisionAsync(int id, CancellationToken cancellationToken = default) =>
        PostTextAsync<DashboardDefaultsStatus>($"api/v1/me/dashboard-v2/history/{id}/restore", "", cancellationToken);

    /// <summary>The whole user's dashboard back to the release, every view at once.</summary>
    public Task<DashboardDefaultsStatus> ResetUserDashboardV2ToReleaseAsync(CancellationToken cancellationToken = default) =>
        PostTextAsync<DashboardDefaultsStatus>("api/v1/me/dashboard-v2/reset-all", "", cancellationToken);

    /// <summary>The views named made the agent's own default, from a file, or the newest shipped or waiting when <paramref name="file"/> is empty.</summary>
    public Task<DashboardDefaultsStatus> LoadDefaultDashboardV2ViewsAsync(IEnumerable<string> views, string file = "", CancellationToken cancellationToken = default) =>
        PostTextAsync<DashboardDefaultsStatus>($"api/v1/dashboard-v2/default/views?views={Escape(string.Join(',', views))}", file, cancellationToken);

    /// <summary>The views named of the agent's default back to the shipped ones.</summary>
    public Task<DashboardDefaultsStatus> ResetDefaultDashboardV2ViewsAsync(IEnumerable<string> views, CancellationToken cancellationToken = default) =>
        DeleteAsync<DashboardDefaultsStatus>($"api/v1/dashboard-v2/default/views?views={Escape(string.Join(',', views))}", cancellationToken);

    /// <summary>The views named of the user's dashboard, as a file another agent loads.</summary>
    public async Task<string> ExportUserDashboardV2Async(IEnumerable<string> views, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"api/v1/me/dashboard-v2/export?views={Escape(string.Join(',', views))}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    /// <summary>A body that is the client's own text, with an answer; a problem-details error becomes an <see cref="AgentApiException"/>.</summary>
    private async Task<TResult> PostTextAsync<TResult>(string path, string text, CancellationToken cancellationToken)
    {
        using var content = new StringContent(text, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(path, content, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TResult>(cancellationToken)
            ?? throw new AgentApiException((int)response.StatusCode, "Empty answer");
    }

    /// <summary>A body that is the client's own text, sent as it is.</summary>
    private async Task PutTextAsync(string path, string text, CancellationToken cancellationToken)
    {
        using var content = new StringContent(text, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.PutAsync(path, content, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    // System

    public Task<SystemOverview> GetSystemAsync(CancellationToken cancellationToken = default) =>
        GetAsync<SystemOverview>("api/v1/system", cancellationToken);

    /// <summary>How much of the running session's store nothing uses; 409 while the session is stopped.</summary>
    public Task<StoreReclaimable> GetReclaimableAsync(CancellationToken cancellationToken = default) =>
        GetAsync<StoreReclaimable>("api/v1/system/reclaimable", cancellationToken);

    /// <summary><c>images</c>, <c>volumes</c> or <c>networks</c>.</summary>
    public Task<CleanupResult> CleanupAsync(string target, CancellationToken cancellationToken = default) =>
        PostJsonAsync<object?, CleanupResult>($"api/v1/system/cleanup/{Escape(target)}", null, cancellationToken);

    // Sign-in

    public Task<LoginStatus> GetLoginStatusAsync(CancellationToken cancellationToken = default) =>
        GetAsync<LoginStatus>("api/v1/login", cancellationToken);

    public Task<LoginResult> LoginAsync(string username, string password, CancellationToken cancellationToken = default) =>
        PostJsonAsync<LoginRequest, LoginResult>("api/v1/login", new LoginRequest(username, password), cancellationToken);

    public Task LogoutAsync(CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/logout", cancellationToken);

    public Task SetLoginCredentialsAsync(string username, string password, CancellationToken cancellationToken = default) =>
        PutJsonAsync("api/v1/login/credentials", new SetCredentialsRequest(username, password), cancellationToken);

    public Task<ApiTokenResult> RenewApiTokenAsync(CancellationToken cancellationToken = default) =>
        PostJsonAsync<object?, ApiTokenResult>("api/v1/login/api-token", null, cancellationToken);

    /// <summary>The current API token, to show again; a 404 problem when none has been created.</summary>
    public Task<ApiTokenResult> GetApiTokenAsync(CancellationToken cancellationToken = default) =>
        GetAsync<ApiTokenResult>("api/v1/login/api-token", cancellationToken);

    // Saved logins (the host browser pane's picker, edited in Settings)

    public Task<IReadOnlyList<SavedLogin>> GetSavedLoginsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<SavedLogin>>("api/v1/saved-logins", cancellationToken);

    public Task<SavedLogin> CreateSavedLoginAsync(SavedLoginInput input, CancellationToken cancellationToken = default) =>
        PostJsonAsync<SavedLoginInput, SavedLogin>("api/v1/saved-logins", input, cancellationToken);

    public Task<SavedLogin> UpdateSavedLoginAsync(string id, SavedLoginInput input, CancellationToken cancellationToken = default) =>
        PostJsonAsync<SavedLoginInput, SavedLogin>($"api/v1/saved-logins/{Escape(id)}", input, cancellationToken, HttpMethod.Put);

    public Task DeleteSavedLoginAsync(string id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/saved-logins/{Escape(id)}", cancellationToken);

    // Notifications (Settings → Notifications)

    /// <summary>The notifications raised after <paramref name="after"/>, oldest first, and the last id raised; <c>long.MaxValue</c> asks for none, only where the list stands.</summary>
    public Task<NotificationList> GetNotificationsAsync(long after, CancellationToken cancellationToken = default) =>
        GetAsync<NotificationList>($"api/v1/notifications?after={after}", cancellationToken);

    public Task<NotificationSettings> GetNotificationSettingsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<NotificationSettings>("api/v1/notifications/settings", cancellationToken);

    public Task<NotificationSettings> SetNotificationSettingsAsync(NotificationSettings settings, CancellationToken cancellationToken = default) =>
        PostJsonAsync<NotificationSettings, NotificationSettings>("api/v1/notifications/settings", settings, cancellationToken, HttpMethod.Put);

    /// <summary>Whether the agent can send to phones, and the phones it sends to.</summary>
    public Task<NotificationDevices> GetNotificationDevicesAsync(CancellationToken cancellationToken = default) =>
        GetAsync<NotificationDevices>("api/v1/notifications/devices", cancellationToken);

    /// <summary>This device, and the Firebase token its notifications go to; registering again with the same token only refreshes it.</summary>
    public Task<NotificationDevice> RegisterNotificationDeviceAsync(RegisterDeviceRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<RegisterDeviceRequest, NotificationDevice>("api/v1/notifications/devices", request, cancellationToken);

    /// <summary>A device no longer sent to.</summary>
    public Task RemoveNotificationDeviceAsync(string id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/notifications/devices/{Escape(id)}", cancellationToken);

    // Agent update (Settings → Agent update)

    public Task<AgentUpdateStatus> GetAgentUpdateAsync(CancellationToken cancellationToken = default) =>
        GetAsync<AgentUpdateStatus>("api/v1/agent/update", cancellationToken);

    public Task<AgentUpdateStatus> SetAgentUpdateSettingsAsync(AgentUpdateSettings settings, CancellationToken cancellationToken = default) =>
        PostJsonAsync<AgentUpdateSettings, AgentUpdateStatus>("api/v1/agent/update/settings", settings, cancellationToken, HttpMethod.Put);

    /// <summary>Update now: the agent installs the newer installer in its package folder as soon as nothing is being transferred.</summary>
    public Task<AgentUpdateStatus> UpdateAgentAsync(CancellationToken cancellationToken = default) =>
        ReadAsync<AgentUpdateStatus>(HttpMethod.Post, "api/v1/agent/update", cancellationToken);

    /// <summary>Stops an update that has not started: the countdown every client shows, or one waiting for the transfers.</summary>
    public Task<AgentUpdateStatus> CancelAgentUpdateAsync(CancellationToken cancellationToken = default) =>
        ReadAsync<AgentUpdateStatus>(HttpMethod.Post, "api/v1/agent/update/cancel", cancellationToken);

    /// <summary>The latest release of the agent on GitHub.</summary>
    public Task<LatestRelease> GetLatestAgentReleaseAsync(CancellationToken cancellationToken = default) =>
        GetAsync<LatestRelease>("api/v1/agent/update/latest", cancellationToken);

    /// <summary>Install from GitHub: the agent runs the newest release's <see cref="LatestRelease.InstallCommand"/> on its machine.</summary>
    public Task InstallAgentFromGitHubAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "api/v1/agent/update/from-github", cancellationToken);

    // MCP server (Settings → MCP server)

    /// <param name="address">How the machine that will run the install command reaches this agent; empty for the agent's own address.</param>
    public Task<McpStatus> GetMcpSettingsAsync(string address = "", CancellationToken cancellationToken = default) =>
        GetAsync<McpStatus>(address.Length > 0 ? $"api/v1/mcp/settings?address={Escape(address)}" : "api/v1/mcp/settings", cancellationToken);

    public Task<McpStatus> SetMcpSettingsAsync(McpSettings settings, CancellationToken cancellationToken = default) =>
        PostJsonAsync<McpSettings, McpStatus>("api/v1/mcp/settings", settings, cancellationToken, HttpMethod.Put);

    /// <summary>Where the browser saves the skill from: the agent hands out its own copy.</summary>
    public Uri McpSkillDownloadUrl() => new(http.BaseAddress!, "api/v1/mcp/skill");

    /// <param name="ssh">The machine to ask, as ssh takes it; empty asks the agent's own.</param>
    public Task<IReadOnlyList<SkillClient>> GetSkillClientsAsync(string ssh = "", CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<SkillClient>>(ssh.Length > 0 ? $"api/v1/mcp/skill/clients?ssh={Escape(ssh)}" : "api/v1/mcp/skill/clients", cancellationToken);

    /// <summary>Runs that client's own installer, here or over ssh on the machine the client lives on.</summary>
    public Task<SkillInstallResult> InstallMcpSkillAsync(SkillInstallRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<SkillInstallRequest, SkillInstallResult>("api/v1/mcp/skill/install", request, cancellationToken);

    // Testing (Settings → Testing)

    public Task<TestingSettings> GetTestingSettingsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<TestingSettings>("api/v1/testing", cancellationToken);

    public Task<TestingSettings> SetTestingSettingsAsync(TestingSettings settings, CancellationToken cancellationToken = default) =>
        PostJsonAsync<TestingSettings, TestingSettings>("api/v1/testing", settings, cancellationToken, HttpMethod.Put);

    // Image security check (Settings → Security)

    /// <summary>Settings → Security → Session at agent start.</summary>
    public Task<AgentStartSettings> GetAgentStartSettingsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<AgentStartSettings>("api/v1/agent-start", cancellationToken);

    public Task<AgentStartSettings> SetAgentStartSettingsAsync(AgentStartSettings settings, CancellationToken cancellationToken = default) =>
        PostJsonAsync<AgentStartSettings, AgentStartSettings>("api/v1/agent-start", settings, cancellationToken, HttpMethod.Put);

    public Task<PluginList> GetPluginsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<PluginList>("api/v1/plugins", cancellationToken);

    public Task<PluginList> InstallPluginAsync(string path, CancellationToken cancellationToken = default) =>
        PostJsonAsync<InstallPluginRequest, PluginList>("api/v1/plugins", new InstallPluginRequest(path), cancellationToken);

    public Task<PluginList> SwitchPluginAsync(string name, bool enabled, CancellationToken cancellationToken = default) =>
        PostJsonAsync<PluginSwitch, PluginList>($"api/v1/plugins/{Uri.EscapeDataString(name)}", new PluginSwitch(enabled), cancellationToken, HttpMethod.Put);

    public Task<PluginList> RemovePluginAsync(string name, CancellationToken cancellationToken = default) =>
        DeleteAsync<PluginList>($"api/v1/plugins/{Uri.EscapeDataString(name)}", cancellationToken);

    public Task<IReadOnlyList<AgentLogEntry>> GetPluginLogAsync(string name, int? tail = null, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<AgentLogEntry>>($"api/v1/plugins/{Uri.EscapeDataString(name)}/log{(tail is { } count ? $"?tail={count}" : "")}", cancellationToken);

    public Task<ImageSecuritySettings> GetImageSecuritySettingsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<ImageSecuritySettings>("api/v1/image-security", cancellationToken);

    public Task<ImageSecuritySettings> SetImageSecuritySettingsAsync(ImageSecuritySettings settings, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ImageSecuritySettings, ImageSecuritySettings>("api/v1/image-security", settings, cancellationToken, HttpMethod.Put);

    // Publishing (Settings → Publishing, and Publish on a container)

    public Task<PublishingSettings> GetPublishingSettingsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<PublishingSettings>("api/v1/publishing/settings", cancellationToken);

    public Task<PublishingSettings> SetPublishingSettingsAsync(PublishingSettings settings, CancellationToken cancellationToken = default) =>
        PostJsonAsync<PublishingSettings, PublishingSettings>("api/v1/publishing/settings", settings, cancellationToken, HttpMethod.Put);

    public Task<PublishingSetupResult> SetUpPublishingAsync(CancellationToken cancellationToken = default) =>
        PostJsonAsync<object, PublishingSetupResult>("api/v1/publishing/setup", new { }, cancellationToken);

    public async Task<IReadOnlyList<Publication>> ListPublicationsAsync(CancellationToken cancellationToken = default) =>
        (await GetAsync<PublicationList>("api/v1/publications", cancellationToken)).Publications;

    public Task<Publication> PublishAsync(PublishRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<PublishRequest, Publication>("api/v1/publications", request, cancellationToken);

    public Task UnpublishAsync(string hostname, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/publications/{Escape(hostname)}", cancellationToken);

    /// <summary>Asks the application again whether it has a login of its own; the publication with its access as it stands.</summary>
    public Task<Publication> CheckPublicationAsync(string hostname, CancellationToken cancellationToken = default) =>
        PostJsonAsync<object, Publication>($"api/v1/publications/{Escape(hostname)}/check", new { }, cancellationToken);

    /// <summary>The proxy's login in front of the name even when its application has its own, or not.</summary>
    public Task<Publication> SetPublicationForceLoginAsync(string hostname, bool force, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ForceLoginRequest, Publication>($"api/v1/publications/{Escape(hostname)}/force-login", new ForceLoginRequest(force), cancellationToken, HttpMethod.Put);

    /// <summary>Where the proxy plugin's own page is shown, through the agent: every name, its users and their passwords.</summary>
    public Uri PublishingPluginUrl() => new(http.BaseAddress!, "api/v1/publishing/plugin/");

    // Host terminal

    public Task<TerminalStatus> GetTerminalStatusAsync(CancellationToken cancellationToken = default) =>
        GetAsync<TerminalStatus>("api/v1/terminal/status", cancellationToken);

    /// <summary>The host shell's WebSocket, in the same protocol as a container's exec stream.</summary>
    public Uri HostTerminalStreamUrl() => WebSocketUrl("api/v1/terminal/stream");

    /// <summary>
    /// Where the agent says what changed (<c>ChangeNotice</c> per message), so a
    /// screen reads its list when something happened instead of on a clock.
    /// </summary>
    public Uri ChangeStreamUrl() => WebSocketUrl("api/v1/events/stream");

    /// <summary>Whether the agent is listening to <c>wslc events</c> right now, or the screens are reading on their own clock.</summary>
    public Task<EventStatus> GetEventStatusAsync(CancellationToken cancellationToken = default) =>
        GetAsync<EventStatus>("api/v1/events/status", cancellationToken);

    /// <summary>The last events the agent heard from <c>wslc events</c>, newest first: what happened, to what and when.</summary>
    public Task<IReadOnlyList<WslcEventEntry>> GetRecentEventsAsync(int limit = 50, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<WslcEventEntry>>($"api/v1/events/recent?limit={limit}", cancellationToken);

    public Task<NativeTerminalResult> OpenNativeHostTerminalAsync(string command = "", CancellationToken cancellationToken = default) =>
        PostJsonAsync<OpenTerminalRequest, NativeTerminalResult>("api/v1/terminal/open-native", new OpenTerminalRequest(command), cancellationToken);

    public Task<TerminalJob> PrepareTerminalJobAsync(string job, CancellationToken cancellationToken = default) =>
        PostJsonAsync<object?, TerminalJob>($"api/v1/terminal/jobs/{Escape(job)}", null, cancellationToken);

    /// <summary>Whether a job's script is still under way.</summary>
    public Task<TerminalJobState> GetTerminalJobStateAsync(string job, CancellationToken cancellationToken = default) =>
        GetAsync<TerminalJobState>($"api/v1/terminal/jobs/{Escape(job)}", cancellationToken);

    /// <summary>Asks a running job to stop at its next safe place; says so when there is nothing to stop.</summary>
    public Task<TerminalJobStop> StopTerminalJobAsync(string job, CancellationToken cancellationToken = default) =>
        PostJsonAsync<object?, TerminalJobStop>($"api/v1/terminal/jobs/{Escape(job)}/stop", null, cancellationToken);

    // Registry

    public Task<IReadOnlyList<RegistryLogin>> GetRegistryLoginsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<RegistryLogin>>("api/v1/registry/logins", cancellationToken);

    public Task RegistryLoginAsync(RegistryLoginRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync("api/v1/registry/login", request, cancellationToken);

    public Task RegistryLogoutAsync(string server = "", CancellationToken cancellationToken = default) =>
        PostJsonAsync("api/v1/registry/logout", new RegistryLogoutRequest(server), cancellationToken);

    // The agent's own log

    /// <summary>The last <paramref name="tail"/> entries, or every entry from <paramref name="from"/> on: what a page anchors itself to so its list only grows at the end.</summary>
    /// <summary>The log, abridged (a command's outcome, not its output): the last <paramref name="tail"/> entries, or the entries after the one with id <paramref name="after"/>.</summary>
    public Task<IReadOnlyList<AgentLogEntry>> GetAgentLogsAsync(int tail = 500, int? after = null, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<AgentLogEntry>>(after is { } last ? $"api/v1/logs?after={last}" : $"api/v1/logs?tail={tail}", cancellationToken);

    /// <summary>The entries with these ids, whole: a command's output entire.</summary>
    public Task<IReadOnlyList<AgentLogEntry>> GetAgentLogEntriesAsync(IReadOnlyList<int> entryIds, CancellationToken cancellationToken = default) =>
        PostJsonAsync<LogEntriesRequest, IReadOnlyList<AgentLogEntry>>("api/v1/logs/entries", new LogEntriesRequest(entryIds), cancellationToken);

    public Task<DeleteLogEntriesResult> DeleteAgentLogEntriesAsync(IReadOnlyList<int> entryIds, CancellationToken cancellationToken = default) =>
        PostJsonAsync<DeleteLogEntriesRequest, DeleteLogEntriesResult>("api/v1/logs/delete", new DeleteLogEntriesRequest(entryIds), cancellationToken);

    /// <summary>The whole log, every file emptied: the entries past the tail included.</summary>
    /// <summary>Has the agent write in its log something this client showed its user as a warning or an error.</summary>
    public Task ReportClientAsync(ClientReport report, CancellationToken cancellationToken = default) =>
        PostJsonAsync("api/v1/logs/client", report, cancellationToken);

    public Task<DeleteLogEntriesResult> ClearAgentLogsAsync(CancellationToken cancellationToken = default) =>
        DeleteAsync<DeleteLogEntriesResult>("api/v1/logs", cancellationToken);

    // Native clients

    public Task<ClientPackageInfo> GetClientPackageAsync(string platform, CancellationToken cancellationToken = default) =>
        GetAsync<ClientPackageInfo>($"api/v1/clients/{Escape(platform)}", cancellationToken);

    /// <summary>Where a browser downloads the client installer.</summary>
    public Uri ClientPackageDownloadUrl(string platform) => new(http.BaseAddress!, $"api/v1/clients/{Escape(platform)}/download");

    /// <summary>
    /// Streams the client installer to <paramref name="destinationPath"/>. Use
    /// an <see cref="HttpClient"/> without a timeout: the APK is tens of
    /// megabytes and may travel over a slow link — which is why it reports what
    /// it has read so far, and the whole size when the agent tells it, to
    /// <paramref name="progress"/>: the client shows that while it waits.
    /// </summary>
    public async Task DownloadClientPackageAsync(
        string platform,
        string destinationPath,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"api/v1/clients/{Escape(platform)}/download", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 1 << 20, useAsync: true);

        var buffer = new byte[1 << 20];
        long received = 0;
        long reported = 0;
        progress?.Report(new DownloadProgress(0, total));
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            // Every half megabyte: often enough to look alive on a slow link,
            // rarely enough not to repaint a toast on every buffer.
            if (received - reported >= 512 * 1024)
            {
                reported = received;
                progress?.Report(new DownloadProgress(received, total));
            }
        }

        progress?.Report(new DownloadProgress(received, total ?? received));
    }

    // Sessions

    public async Task<SessionsResponse> GetSessionsAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<SessionsResponse>("api/v1/sessions", cancellationToken)
        ?? new SessionsResponse([], "");

    public Task SelectSessionAsync(string name, CancellationToken cancellationToken = default) =>
        PostJsonAsync("api/v1/sessions/select", new SelectSessionRequest(name), cancellationToken);

    /// <summary>Starts a session; an empty name means the one the agent targets.</summary>
    public Task<SessionActionResult> StartSessionAsync(string name, CancellationToken cancellationToken = default) =>
        PostJsonAsync<SessionActionRequest, SessionActionResult>("api/v1/sessions/start", new SessionActionRequest(name), cancellationToken);

    /// <summary>Stops a session, and everything running in it; an empty name means the one the agent targets.</summary>
    public Task<SessionActionResult> StopSessionAsync(string name, CancellationToken cancellationToken = default) =>
        PostJsonAsync<SessionActionRequest, SessionActionResult>("api/v1/sessions/stop", new SessionActionRequest(name), cancellationToken);

    // Containers

    /// <param name="stats">False for a caller that shows no CPU nor memory: the answer comes without waiting for them to be measured.</param>
    public async Task<ContainerListResponse> GetContainersAsync(bool all = true, bool helpers = false, CancellationToken cancellationToken = default, bool stats = true) =>
        await http.GetFromJsonAsync<ContainerListResponse>($"api/v1/containers?all={Flag(all)}&helpers={Flag(helpers)}&stats={Flag(stats)}", cancellationToken)
        ?? new ContainerListResponse([], new ContainerAggregate(0, 1, 0));

    public Task<ContainerCreated> CreateContainerAsync(ContainerLaunchRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ContainerLaunchRequest, ContainerCreated>("api/v1/containers", request, cancellationToken);

    public Task<ContainerCreated> RunContainerAsync(ContainerLaunchRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ContainerLaunchRequest, ContainerCreated>("api/v1/containers/run", request, cancellationToken);

    /// <summary>The form against itself and the machine before a run, create or recreate; <paramref name="source"/> is the container being recreated, if any.</summary>
    public Task<LaunchCheck> CheckContainerLaunchAsync(ContainerLaunchRequest request, string source = "", CancellationToken cancellationToken = default) =>
        PostJsonAsync<LaunchCheckRequest, LaunchCheck>("api/v1/containers/launch-check", new LaunchCheckRequest(request, source), cancellationToken);

    public Task<IReadOnlyList<ContainerLaunch>> GetContainerLaunchesAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<ContainerLaunch>>("api/v1/containers/launches", cancellationToken);

    /// <summary>Run as a job the agent owns: returns at once, the image is pulled first when it is not local.</summary>
    public Task<ContainerLaunch> LaunchContainerAsync(ContainerLaunchRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ContainerLaunchRequest, ContainerLaunch>("api/v1/containers/launches", request, cancellationToken);

    public Task<ContainerLaunchRequest> GetContainerLaunchRequestAsync(string id, CancellationToken cancellationToken = default) =>
        GetAsync<ContainerLaunchRequest>($"api/v1/containers/launches/{Escape(id)}/request", cancellationToken);

    public Task CancelContainerLaunchAsync(string id, CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/containers/launches/{Escape(id)}/cancel", cancellationToken);

    /// <summary>Forgets a run that failed or was cancelled, so its row goes for every client; 409 while it is still on its way.</summary>
    public Task DismissContainerLaunchAsync(string id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/containers/launches/{Escape(id)}", cancellationToken);

    /// <summary>The files on their way in and out of containers, counted by the agent: the ring on the container's row.</summary>
    public Task<IReadOnlyList<ContainerTransfer>> GetContainerTransfersAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<ContainerTransfer>>("api/v1/containers/transfers", cancellationToken);

    /// <summary>Stops one transfer wherever it was started from: the request is abandoned and the staged bytes go with it.</summary>
    public Task CancelContainerTransferAsync(string id, CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/containers/transfers/{Escape(id)}/cancel", cancellationToken);

    /// <summary>Forgets a transfer that failed or was cancelled, so its ring goes for every client; 409 while it is still on its way.</summary>
    public Task DismissContainerTransferAsync(string id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/containers/transfers/{Escape(id)}", cancellationToken);

    /// <summary>
    /// Says what this client is about to move before any of it moves:
    /// the files take their places at the back of
    /// the agent's queue, in this order, and the ids that come back are what
    /// make them this client's own.
    /// </summary>
    public Task<AnnouncedTransfers> AnnounceContainerTransfersAsync(string container, AnnounceTransfersRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<AnnounceTransfersRequest, AnnouncedTransfers>($"api/v1/containers/{Escape(container)}/files/queue", request, cancellationToken);

    /// <summary>Lets a whole announcement go: the files of it still waiting their turn leave the queue, for every client at once.</summary>
    public Task DropContainerTransferBatchAsync(string batch, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/containers/transfers/batch/{Escape(batch)}", cancellationToken);

    public Task<ContainerCreated> RecreateContainerAsync(string container, ContainerLaunchRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ContainerLaunchRequest, ContainerCreated>($"api/v1/containers/{Escape(container)}/recreate", request, cancellationToken);

    /// <summary>Starts moving the container to another image: the pull started (its console follows it), then a recreate the agent runs on its own.</summary>
    public Task<ImagePullState> UpdateContainerImageAsync(string container, string image, bool patch = false, ContainerLaunchRequest? form = null, CancellationToken cancellationToken = default) =>
        PostJsonAsync<UpdateContainerImageRequest, ImagePullState>($"api/v1/containers/{Escape(container)}/update-image", new UpdateContainerImageRequest(image, patch, form), cancellationToken);

    public Task KillContainerAsync(string container, CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/containers/{Escape(container)}/kill", cancellationToken);

    /// <summary>Another signal than the one that ends it (<c>HUP</c>); empty for that one.</summary>
    public Task KillContainerAsync(string container, string signal, CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/containers/{Escape(container)}/kill?signal={Escape(signal)}", cancellationToken);

    /// <summary>What runs in the container, a line a process under a line of titles.</summary>
    public Task<IReadOnlyList<string>> GetContainerProcessesAsync(string container, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<string>>($"api/v1/containers/{Escape(container)}/processes", cancellationToken);

    /// <summary>A path of the container as a tar archive, read as it comes.</summary>
    public Task<Stream> ReadContainerArchiveAsync(string container, string path, bool followLink = false, CancellationToken cancellationToken = default) =>
        OpenAsync($"api/v1/containers/{Escape(container)}/archive?path={Escape(path)}&followLink={Flag(followLink)}", cancellationToken);

    /// <summary>The container's whole filesystem as a tar archive, read as it comes.</summary>
    public Task<Stream> ExportContainerFilesystemAsync(string container, CancellationToken cancellationToken = default) =>
        OpenAsync($"api/v1/containers/{Escape(container)}/export", cancellationToken);

    /// <summary>A tar archive into the container: its one entry <paramref name="name"/> copied to <paramref name="path"/>, or, with no name, all of it unpacked in that folder.</summary>
    public async Task WriteContainerArchiveAsync(string container, string path, string name, Stream archive, CancellationToken cancellationToken = default)
    {
        using var content = new StreamContent(archive);
        using var response = await http.PutAsync($"api/v1/containers/{Escape(container)}/archive?path={Escape(path)}&name={Escape(name)}", content, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private async Task<Stream> OpenAsync(string path, CancellationToken cancellationToken)
    {
        var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsStreamAsync(cancellationToken);
    }

    public Task<ContainerDetails> GetContainerDetailsAsync(string container, CancellationToken cancellationToken = default) =>
        GetAsync<ContainerDetails>($"api/v1/containers/{Escape(container)}/details", cancellationToken);

    /// <summary>The container's last <paramref name="tail"/> lines; with <paramref name="since"/> (RFC 3339, the container's own clock) only those from that moment on.</summary>
    public async Task<string> GetContainerLogsAsync(string container, int tail = 200, bool timestamps = false, CancellationToken cancellationToken = default, string since = "") =>
        (await GetAsync<ContainerLogs>($"api/v1/containers/{Escape(container)}/logs?tail={tail}&timestamps={Flag(timestamps)}&since={Escape(since)}", cancellationToken)).Text;

    /// <summary>When the container's logs were cleared in a viewer (the container's clock), or null when the history shows whole.</summary>
    public async Task<DateTimeOffset?> GetContainerLogsClearedAsync(string container, CancellationToken cancellationToken = default) =>
        (await GetAsync<ContainerLogsCleared>($"api/v1/containers/{Escape(container)}/logs/cleared", cancellationToken)).ClearedAt;

    /// <summary>Keeps a viewer's clear: the viewers show only the lines after <paramref name="clearedAt"/>.</summary>
    public Task ClearContainerLogsAsync(string container, DateTimeOffset clearedAt, CancellationToken cancellationToken = default) =>
        PutJsonAsync($"api/v1/containers/{Escape(container)}/logs/cleared", new ContainerLogsCleared(clearedAt), cancellationToken);

    /// <summary>Undoes the clear: the viewers show the history whole again.</summary>
    public Task RestoreContainerLogsAsync(string container, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/containers/{Escape(container)}/logs/cleared", cancellationToken);

    public Task<ContainerStats> GetContainerStatsAsync(string container, CancellationToken cancellationToken = default) =>
        GetAsync<ContainerStats>($"api/v1/containers/{Escape(container)}/stats", cancellationToken);

    /// <summary>Where the browser downloads the container's inspect JSON (<c>name-inspect.json</c>).</summary>
    public Uri ContainerInspectJsonUrl(string container) =>
        new(http.BaseAddress!, $"api/v1/containers/{Escape(container)}/inspect.json");

    /// <summary>One non-interactive command inside the container; a non-zero exit code is the command's own answer.</summary>
    public Task<ContainerExecResult> ExecInContainerAsync(string container, string command, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ContainerExecRequest, ContainerExecResult>($"api/v1/containers/{Escape(container)}/exec", new ContainerExecRequest(command), cancellationToken);

    /// <summary>The interactive terminal's WebSocket, on the agent's own origin (<c>ws://</c> or <c>wss://</c>).</summary>
    public Uri ContainerExecStreamUrl(string container) => WebSocketUrl($"api/v1/containers/{Escape(container)}/exec/stream");

    /// <summary>The WebSocket of a command run in the container with its caller's terminal or streams (<see cref="AttachedSocket"/>).</summary>
    public Uri ContainerExecAttachUrl(string container) => WebSocketUrl($"api/v1/containers/{Escape(container)}/exec/attach");

    /// <summary>The same for what a running container runs itself.</summary>
    public Uri ContainerAttachUrl(string container) => WebSocketUrl($"api/v1/containers/{Escape(container)}/attach");

    /// <summary>The same for a container made and not started yet, which it starts.</summary>
    public Uri ContainerStartAttachUrl(string container) => WebSocketUrl($"api/v1/containers/{Escape(container)}/start/attach");

    /// <summary>
    /// The host browser pane's WebSocket: a new or resumed browser on <paramref name="hostPort"/>,
    /// or, with <paramref name="sessionId"/>, another client's browser joined.
    /// </summary>
    public Uri ContainerBrowseStreamUrl(string container, string hostPort, string sessionId = "") =>
        WebSocketUrl($"api/v1/containers/{Escape(container)}/browse/stream?hostPort={Escape(hostPort)}{(sessionId.Length > 0 ? $"&sessionId={Escape(sessionId)}" : "")}");

    /// <summary>The live host browsers on this container's ports, newest first.</summary>
    public async Task<IReadOnlyList<BrowseSessionInfo>> GetBrowseSessionsAsync(string container, CancellationToken cancellationToken = default) =>
        (await GetAsync<BrowseSessionList>($"api/v1/containers/{Escape(container)}/browse-sessions", cancellationToken)).Sessions;

    /// <summary>
    /// An agent path as a WebSocket address: <c>ws</c> beside http, <c>wss</c> beside https. A native
    /// client's session rides along as <c>access_token</c>, since a WebSocket carries no headers.
    /// </summary>
    private Uri WebSocketUrl(string path)
    {
        var url = new Uri(http.BaseAddress!, path);
        var builder = new UriBuilder(url) { Scheme = url.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" };
        if (access?.Value is { Length: > 0 } token)
        {
            var query = builder.Query.TrimStart('?');
            builder.Query = (query.Length > 0 ? query + "&" : "") + "access_token=" + Escape(token);
        }

        return builder.Uri;
    }

    // Files inside a container

    /// <summary>One directory of the container: its entries, directories first.</summary>
    public Task<ContainerFileListing> ListContainerFilesAsync(string container, string path = "/", CancellationToken cancellationToken = default) =>
        GetAsync<ContainerFileListing>($"api/v1/containers/{Escape(container)}/files?path={Escape(path)}", cancellationToken);

    /// <summary>Where the browser downloads one file of the container.</summary>
    public Uri ContainerFileUrl(string container, string path, string queued = "") =>
        new(http.BaseAddress!, DownloadPath(container, path, queued));

    /// <summary>
    /// The file's bytes into <paramref name="destination"/>, as they arrive: a
    /// native client writes them to the file the user picked, of whatever size
    /// and whatever kind. The browser needs none of this — it downloads from
    /// <see cref="ContainerFileUrl"/> itself — and the agent counts what it
    /// sends either way, so the ring on the container's row is the same one.
    /// </summary>
    public async Task DownloadContainerFileAsync(string container, string path, Stream destination, string queued = "", CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(DownloadPath(container, path, queued), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await source.CopyToAsync(destination, cancellationToken);
    }

    /// <summary>The file's text, for the editor; a directory or a file over a megabyte is refused.</summary>
    public Task<ContainerFileContent> ReadContainerFileAsync(string container, string path, CancellationToken cancellationToken = default) =>
        GetAsync<ContainerFileContent>($"api/v1/containers/{Escape(container)}/files/content?path={Escape(path)}", cancellationToken);

    public Task<ContainerFileEntry> WriteContainerFileAsync(string container, string path, string content, CancellationToken cancellationToken = default) =>
        PostJsonAsync<WriteFileRequest, ContainerFileEntry>($"api/v1/containers/{Escape(container)}/files/content", new WriteFileRequest(path, content), cancellationToken, HttpMethod.Put);

    /// <summary>
    /// Puts a file into a directory of the container, keeping its name.
    /// <paramref name="size"/> is what the file measures, so the agent's job
    /// knows what it is counting towards and the ring on the container's row
    /// has a percentage; without it the row can only say that something is on
    /// its way.
    /// </summary>
    public async Task<ContainerFileEntry> UploadContainerFileAsync(string container, string directory, string name, Stream content, long size = 0, string queued = "", CancellationToken cancellationToken = default)
    {
        using var response = await PostFileAsync(UploadPath(container, directory, size, queued), content, name, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ContainerFileEntry>(cancellationToken)
            ?? throw new AgentApiException((int)response.StatusCode, "Empty answer");
    }

    /// <summary>
    /// Where a browser posts a file itself, which is how the web UI uploads:
    /// .NET in WebAssembly cannot stream a request, so it would hold the whole
    /// file in memory. Same endpoint, same job, same ring.
    /// </summary>
    public Uri ContainerFileUploadUrl(string container, string directory, long size, string queued = "") =>
        new(http.BaseAddress!, UploadPath(container, directory, size, queued));

    private static string DownloadPath(string container, string path, string queued = "") =>
        $"api/v1/containers/{Escape(container)}/files/download?path={Escape(path)}{Queued(queued)}";

    private static string UploadPath(string container, string directory, long size, string queued) =>
        $"api/v1/containers/{Escape(container)}/files/upload?path={Escape(directory)}&size={size}{Queued(queued)}";

    /// <summary>The place in the agent's queue this file was given, when it has one; without it the agent makes a job on the spot.</summary>
    private static string Queued(string queued) => queued.Length > 0 ? $"&queued={Escape(queued)}" : "";

    public Task DeleteContainerFileAsync(string container, string path, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/containers/{Escape(container)}/files?path={Escape(path)}", cancellationToken);

    public Task<ContainerFileEntry> MakeContainerDirectoryAsync(string container, string path, CancellationToken cancellationToken = default) =>
        PostJsonAsync<MakeDirectoryRequest, ContainerFileEntry>($"api/v1/containers/{Escape(container)}/files/mkdir", new MakeDirectoryRequest(path), cancellationToken);

    public Task<ContainerFileEntry> RenameContainerFileAsync(string container, string source, string destination, CancellationToken cancellationToken = default) =>
        PostJsonAsync<MoveFileRequest, ContainerFileEntry>($"api/v1/containers/{Escape(container)}/files/rename", new MoveFileRequest(source, destination), cancellationToken);

    public Task<ContainerFileEntry> CopyContainerFileAsync(string container, string source, string destination, CancellationToken cancellationToken = default) =>
        PostJsonAsync<MoveFileRequest, ContainerFileEntry>($"api/v1/containers/{Escape(container)}/files/copy", new MoveFileRequest(source, destination), cancellationToken);

    /// <summary>Opens a terminal window on the agent's desktop; only the agent's own machine may ask.</summary>
    public Task<NativeTerminalResult> OpenContainerTerminalAsync(string container, string command = "", CancellationToken cancellationToken = default) =>
        PostJsonAsync<OpenTerminalRequest, NativeTerminalResult>($"api/v1/containers/{Escape(container)}/open-terminal", new OpenTerminalRequest(command), cancellationToken);

    /// <summary>The same JSON as text, for a host that saves the file itself instead of letting the browser download it.</summary>
    public async Task<string> GetContainerInspectJsonAsync(string container, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"api/v1/containers/{Escape(container)}/inspect.json", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    /// <summary>The launch form read from an inspect JSON (or an exported launch request) the user loaded.</summary>
    public Task<ContainerLaunchRequest> ParseLaunchFormAsync(string json, CancellationToken cancellationToken = default) =>
        PostJsonAsync<LaunchFormSource, ContainerLaunchRequest>("api/v1/containers/launch-form", new LaunchFormSource(json), cancellationToken);

    // Backups: a container's started here, followed with the volume's (below) by their kind.

    /// <summary>What of the container (<see cref="BackupWhat"/>) backed up into a folder of its own in its backup folder, or <paramref name="folder"/>; <paramref name="stop"/>, the user agreed to stop what runs; returns at once, the agent runs it.</summary>
    public Task<BackupJob> BackupContainerAsync(string name, string what, bool stop = false, string folder = "", CancellationToken cancellationToken = default) =>
        PostJsonAsync<BackupContainerRequest, BackupJob>($"api/v1/containers/{Escape(name)}/backup", new BackupContainerRequest(what, folder, stop), cancellationToken);

    /// <summary>The project backed up, box by box as <paramref name="picks"/> decide (null: its settings); <paramref name="stop"/>, the user agreed to stop what runs; returns at once, the agent runs it.</summary>
    public Task<BackupJob> BackupProjectAsync(string name, bool stop = false, IReadOnlyDictionary<string, bool>? picks = null, string folder = "", CancellationToken cancellationToken = default) =>
        PostJsonAsync<BackupProjectRequest, BackupJob>($"api/v1/projects/{Escape(name)}/backup", new BackupProjectRequest(folder, stop, picks), cancellationToken);

    /// <summary>What a project's backup can hold, as its tree draws it, and what its settings decide themselves.</summary>
    public Task<ProjectTree> GetProjectBackupTreeAsync(string name, CancellationToken cancellationToken = default) =>
        GetAsync<ProjectTree>($"api/v1/project-backups/tree?name={Escape(name)}", cancellationToken);

    /// <summary>A project's backup put back into <paramref name="project"/>: its Compose file when <paramref name="file"/> says so, and its containers, those named (null: every one; empty: none); returns at once, the agent runs it.</summary>
    public Task<BackupJob> RestoreProjectAsync(string folder, string project, IReadOnlyList<string>? containers = null, bool file = true, CancellationToken cancellationToken = default) =>
        PostJsonAsync<RestoreProjectRequest, BackupJob>("api/v1/projects/restore", new RestoreProjectRequest(folder, project, containers, file), cancellationToken);

    /// <summary>A container's backup put back, what it holds, into <paramref name="container"/>, created when it is not there; returns at once, the agent runs it.</summary>
    public Task<BackupJob> RestoreContainerAsync(string folder, string container, string what = "", CancellationToken cancellationToken = default) =>
        PostJsonAsync<RestoreContainerRequest, BackupJob>("api/v1/containers/restore", new RestoreContainerRequest(folder, container, what), cancellationToken);

    public Task<RestartPolicyInfo> GetRestartPolicyAsync(string container, CancellationToken cancellationToken = default) =>
        GetAsync<RestartPolicyInfo>($"api/v1/containers/{Escape(container)}/restart-policy", cancellationToken);

    public async Task<RestartPolicyInfo> SetRestartPolicyAsync(string container, string policy, CancellationToken cancellationToken = default)
    {
        using var response = await http.PutAsJsonAsync($"api/v1/containers/{Escape(container)}/restart-policy", new SetRestartPolicyRequest(policy), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<RestartPolicyInfo>(cancellationToken) ?? RestartPolicyInfo.None;
    }

    // Host

    /// <summary>One level of the agent machine's folders; with <paramref name="files"/> (<c>.yaml,.yml</c>), the folder's files of those kinds too.</summary>
    public Task<HostFolderListing> GetHostFoldersAsync(string path = "", CancellationToken cancellationToken = default, string files = "") =>
        GetAsync<HostFolderListing>($"api/v1/host/folders?path={Escape(path)}{(files.Length > 0 ? $"&files={Escape(files)}" : "")}", cancellationToken);

    public Task<HostFolderListing> CreateHostFolderAsync(string parent, string name, CancellationToken cancellationToken = default) =>
        PostJsonAsync<CreateHostFolderRequest, HostFolderListing>("api/v1/host/folders", new CreateHostFolderRequest(parent, name), cancellationToken);

    public Task StartContainerAsync(string container, CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/containers/{Escape(container)}/start", cancellationToken);

    /// <param name="timeout">The seconds it is given to stop before it is killed; null for its own.</param>
    public Task StopContainerAsync(string container, CancellationToken cancellationToken = default, int? timeout = null) =>
        PostAsync($"api/v1/containers/{Escape(container)}/stop{Within(timeout)}", cancellationToken);

    /// <param name="timeout">The seconds it is given to stop before it is killed; null for its own.</param>
    public Task RestartContainerAsync(string container, CancellationToken cancellationToken = default, int? timeout = null) =>
        PostAsync($"api/v1/containers/{Escape(container)}/restart{Within(timeout)}", cancellationToken);

    private static string Within(int? timeout) => timeout is { } seconds ? $"?timeout={seconds}" : "";

    /// <summary>Lets go of why the container did not start: it stops being said on it, and on its project, for every client.</summary>
    public Task ForgetContainerStartErrorAsync(string container, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/containers/{Escape(container)}/start-error", cancellationToken);

    public Task RemoveContainerAsync(string container, bool force = false, CancellationToken cancellationToken = default, bool volumes = false) =>
        SendAsync(HttpMethod.Delete, $"api/v1/containers/{Escape(container)}?force={Flag(force)}&volumes={Flag(volumes)}", cancellationToken);

    // Images

    public async Task<ImageListResponse> GetImagesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<ImageListResponse>("api/v1/images", cancellationToken)
        ?? new ImageListResponse([], new ImageAggregate(0, 0));

    /// <summary>The version an image not on the machine says it is, asked of its registry with wslc's login for it, or else without one.</summary>
    public Task<RegistryImageVersion> GetRegistryImageVersionAsync(string image, CancellationToken cancellationToken = default) =>
        GetAsync<RegistryImageVersion>($"api/v1/images/registry-version?image={Escape(image)}", cancellationToken);

    /// <summary>The tags the repository of an image has in its registry, asked with wslc's login for it, or else without one.</summary>
    public Task<RegistryImageTags> GetRegistryImageTagsAsync(string image, CancellationToken cancellationToken = default) =>
        GetAsync<RegistryImageTags>($"api/v1/images/registry-tags?image={Escape(image)}", cancellationToken);

    /// <summary>Whether <paramref name="image"/>, or every image when none is named, still holds what the session recorded for its layers.</summary>
    public Task<ImageChecks> CheckImagesAsync(string? image = null, CancellationToken cancellationToken = default) =>
        GetAsync<ImageChecks>(string.IsNullOrWhiteSpace(image) ? "api/v1/images/check" : $"api/v1/images/check?image={Escape(image)}", cancellationToken);

    /// <summary>The checks of one image the agent runs or has just ended, as its pulls.</summary>
    public Task<IReadOnlyList<ImagePullState>> GetImageChecksAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<ImagePullState>>("api/v1/images/checks", cancellationToken);

    /// <summary>Starts the check of an image as a job of the agent's; one already under way is joined.</summary>
    public Task<ImagePullState> StartImageCheckAsync(string reference, CancellationToken cancellationToken = default) =>
        PostJsonAsync<CheckImageRequest, ImagePullState>("api/v1/images/checks", new CheckImageRequest(reference), cancellationToken);

    public Task<ImagePullLog> GetImageCheckLogAsync(string image, CancellationToken cancellationToken = default) =>
        GetAsync<ImagePullLog>($"api/v1/images/checks/log?image={Escape(image)}", cancellationToken);

    public Task<CancelImagePullResult> CancelImageCheckAsync(string image, CancellationToken cancellationToken = default) =>
        PostJsonAsync<CheckImageRequest, CancelImagePullResult>("api/v1/images/checks/cancel", new CheckImageRequest(image), cancellationToken);

    /// <summary>Forgets a check that ended, so its card goes back to the image; 409 while it is still running.</summary>
    public Task DismissImageCheckAsync(string image, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/images/checks?image={Escape(image)}", cancellationToken);

    /// <summary>The containers that stand on an image, found by the image each is pinned to and not by its name.</summary>
    public Task<ImageUsers> GetImageUsersAsync(string image, CancellationToken cancellationToken = default) =>
        GetAsync<ImageUsers>($"api/v1/images/users?image={Escape(image)}", cancellationToken);

    public Task<ImageInspect> GetImageInspectAsync(string reference, CancellationToken cancellationToken = default) =>
        GetAsync<ImageInspect>($"api/v1/images/inspect?reference={Escape(reference)}", cancellationToken);

    /// <summary>A Compose file read into what the agent would do with it: nothing is run.</summary>
    public Task<ComposePlan> PlanProjectAsync(ComposePlanRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ComposePlanRequest, ComposePlan>("api/v1/projects/plan", request, cancellationToken);

    /// <summary>What saving a Compose file as a project would do, with nothing done.</summary>
    public Task<ProjectPreview> PreviewProjectAsync(ProjectUpRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ProjectUpRequest, ProjectPreview>("api/v1/projects/preview", request, cancellationToken);

    /// <summary>Saves a Compose file as a project, as a job of the agent: the answer is the job, to follow with <see cref="GetProjectJobAsync"/>.</summary>
    public Task<ProjectJob> StartProjectAsync(ProjectUpRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ProjectUpRequest, ProjectJob>("api/v1/projects/up", request, cancellationToken);

    /// <summary>Builds the images a Compose file's services are built from, and nothing else, as a job of the agent to follow as a save is.</summary>
    public Task<ProjectJob> BuildProjectAsync(ProjectBuildRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ProjectBuildRequest, ProjectJob>("api/v1/projects/build", request, cancellationToken);

    /// <summary>Of the files of a build context, by the SHA-256 of their bytes, the ones the agent lacks: what there is to send it.</summary>
    public async Task<IReadOnlyList<string>> GetMissingContextFilesAsync(IReadOnlyList<string> hashes, CancellationToken cancellationToken = default) =>
        (await PostJsonAsync<ContextFiles, ContextFiles>("api/v1/projects/contexts/files/missing", new ContextFiles(hashes), cancellationToken)).Hashes;

    /// <summary>
    /// Sends files of a build context, as a tar archive whose entries are
    /// named by the SHA-256 of what they hold. It is a transfer of the
    /// agent's while it lasts, listed under <paramref name="project"/> as
    /// <paramref name="files"/> files into the context <paramref name="context"/>.
    /// </summary>
    public async Task SendContextFilesAsync(Stream archive, string project, string context, int files, CancellationToken cancellationToken = default)
    {
        using var response = await PostFileAsync(ContextFilesPath(project, context, files), archive, "files.tar", cancellationToken);
    }

    private static string ContextFilesPath(string project, string context, int files) =>
        $"api/v1/projects/contexts/files?project={Escape(project)}&context={Escape(context)}&files={files}";

    /// <summary>Where a context's files are sent, for a browser that sends them itself (<c>wslcAgent.sendPickedFiles</c>).</summary>
    public Uri ContextFilesUploadUrl(string project, string context, int files) => new(http.BaseAddress!, ContextFilesPath(project, context, files));

    /// <summary>Gives the agent a build context to build from, as the list of what is in it, its files sent before: how a file read on another machine has its images built on the agent's.</summary>
    public Task<ProjectContext> SendProjectContextAsync(ProjectContextRequest context, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ProjectContextRequest, ProjectContext>("api/v1/projects/contexts", context, cancellationToken);

    public Task<ProjectJob> GetProjectJobAsync(string id, CancellationToken cancellationToken = default) =>
        GetAsync<ProjectJob>($"api/v1/projects/jobs/{Escape(id)}", cancellationToken);

    /// <summary>View image packages and CVEs: the image's Python libraries and every known vulnerability of them, read only.</summary>
    public Task<ImageVulnerabilities> GetImageVulnerabilitiesAsync(string image, CancellationToken cancellationToken = default) =>
        GetAsync<ImageVulnerabilities>($"api/v1/image-security/vulnerabilities?image={Uri.EscapeDataString(image)}", cancellationToken);

    /// <summary>
    /// The same for the image a container stands on, by that image's id: the
    /// name the container was made with may belong to another image by now (a
    /// newer pull took it), and what is read, and what its patch starts from,
    /// is what the container runs.
    /// </summary>
    public Task<ImageVulnerabilities> GetImageVulnerabilitiesAsync(string image, string container, CancellationToken cancellationToken = default) =>
        GetAsync<ImageVulnerabilities>($"api/v1/image-security/vulnerabilities?image={Uri.EscapeDataString(image)}&container={Uri.EscapeDataString(container)}", cancellationToken);

    /// <summary>Zaindari's patch: the image built again with its system packages upgraded, then the containers named moved to it; a build job to follow.</summary>
    public Task<BuildJob> PatchImageAsync(PatchImageRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<PatchImageRequest, BuildJob>("api/v1/image-security/patch", request, cancellationToken);

    /// <summary>What the image's patch changed, from the image to the patch, package by package, and why; <paramref name="image"/> either of them.</summary>
    public Task<PatchChanges> GetPatchChangesAsync(string image, CancellationToken cancellationToken = default) =>
        GetAsync<PatchChanges>($"api/v1/image-security/patch-changes?image={Escape(image)}", cancellationToken);

    /// <summary>The patch's Python lines tried in a container of the image, nothing written: what each would change, or why it would fail.</summary>
    public Task<PatchDryRun> DryRunPatchAsync(PatchDryRunRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<PatchDryRunRequest, PatchDryRun>("api/v1/image-security/patch/dry-run", request, cancellationToken);

    /// <summary>Every vulnerability a person accepted, of every image.</summary>
    public Task<ImageAcceptances> GetImageAcceptancesAsync(CancellationToken cancellationToken = default) =>
        GetAsync<ImageAcceptances>("api/v1/image-security/acceptances", cancellationToken);

    /// <summary>Accepts one vulnerability of an image, with its reason: shown, no longer raised, while no version fixes it.</summary>
    public Task<ImageAcceptance> AcceptImageVulnerabilityAsync(AcceptImageVulnerability request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<AcceptImageVulnerability, ImageAcceptance>("api/v1/image-security/acceptances", request, cancellationToken);

    /// <summary>Withdraws an acceptance: the vulnerability alarms again.</summary>
    public Task WithdrawImageAcceptanceAsync(string image, string ecosystem, string package, string advisory, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete,
            $"api/v1/image-security/acceptances?image={Escape(image)}&ecosystem={Escape(ecosystem)}&package={Escape(package)}&advisory={Escape(advisory)}",
            cancellationToken);

    /// <summary>The project's last save or build: the one under way, or the last one kept however it ended (404 when none was).</summary>
    public Task<ProjectJob> GetProjectLastJobAsync(string name, CancellationToken cancellationToken = default) =>
        GetAsync<ProjectJob>($"api/v1/projects/{Escape(name)}/last-job", cancellationToken);

    /// <summary>The Compose file kept with a project, as it was last saved, whether the save went well or not; 404 when none is kept.</summary>
    public Task<StoredProject> GetStoredProjectAsync(string name, CancellationToken cancellationToken = default) =>
        GetAsync<StoredProject>($"api/v1/projects/{Escape(name)}", cancellationToken);

    /// <summary>A project's containers in the order its services start in, each with the services it depends on.</summary>
    public Task<IReadOnlyList<ProjectMember>> GetProjectContainersAsync(string name, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<ProjectMember>>($"api/v1/projects/{Escape(name)}/containers", cancellationToken);

    /// <summary><c>start</c>, <c>stop</c> or <c>restart</c> on every container of a project, in the order its services start in.</summary>
    public Task<ProjectResult> ProjectVerbAsync(string name, string verb, CancellationToken cancellationToken = default, int? timeout = null) =>
        ReadAsync<ProjectResult>(HttpMethod.Post, $"api/v1/projects/{Escape(name)}/{Escape(verb)}{Within(timeout)}", cancellationToken);

    /// <summary>
    /// A project's logs as one, each line said by its container, in the
    /// order written: the last <paramref name="tail"/> lines of each
    /// container (0: all), or with <paramref name="since"/>, the stamp of a
    /// line already read, the lines after it. <paramref name="services"/>
    /// keeps the containers of those services.
    /// </summary>
    public Task<ProjectLogs> GetProjectLogsAsync(string name, int tail = 200, string since = "", IEnumerable<string>? services = null, CancellationToken cancellationToken = default) =>
        GetAsync<ProjectLogs>($"api/v1/projects/{Escape(name)}/logs?tail={tail}&since={Escape(since)}&services={Escape(string.Join(',', services ?? []))}", cancellationToken);

    /// <summary>Makes a container from a service for one task, and does not start it.</summary>
    public Task<ProjectRunContainer> CreateProjectRunAsync(ProjectRunRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ProjectRunRequest, ProjectRunContainer>("api/v1/projects/run", request, cancellationToken);

    /// <summary>Removes a project's containers and networks, and its volumes only when <paramref name="volumes"/> says so.</summary>
    public Task<ProjectResult> DownProjectAsync(string name, bool volumes, CancellationToken cancellationToken = default) =>
        DownProjectAsync(name, new ProjectDownRequest(volumes), cancellationToken);

    public Task<ProjectResult> DownProjectAsync(string name, ProjectDownRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ProjectDownRequest, ProjectResult>($"api/v1/projects/{Escape(name)}/down", request, cancellationToken);

    /// <summary>
    /// Windows' Open dialog, put on the agent's desktop: for a caller at the
    /// agent's machine, and refused to any other. Answers once the user has
    /// chosen a file or cancelled, with no path in that case.
    /// </summary>
    public Task<ComposeFileOpened> OpenComposeFileAsync(string folder = "", CancellationToken cancellationToken = default) =>
        PostJsonAsync<OpenComposeFileRequest, ComposeFileOpened>("api/v1/projects/open", new OpenComposeFileRequest(folder), cancellationToken);

    /// <summary>What a local image sets for every container made from it; <c>Local</c> false when it has to be pulled first.</summary>
    public Task<ImageDefaults> GetImageDefaultsAsync(string reference, CancellationToken cancellationToken = default) =>
        GetAsync<ImageDefaults>($"api/v1/images/defaults?reference={Escape(reference)}", cancellationToken);

    public Task PullImageAsync(string reference, bool allTags = false, CancellationToken cancellationToken = default) =>
        PostJsonAsync("api/v1/images/pull", new PullImageRequest(reference, allTags), cancellationToken);

    public Task TagImageAsync(string source, string target, CancellationToken cancellationToken = default) =>
        PostJsonAsync("api/v1/images/tag", new TagImageRequest(source, target), cancellationToken);

    public Task RemoveImageAsync(string reference, bool force = false, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/images?reference={Escape(reference)}&force={Flag(force)}", cancellationToken);

    public Task<IReadOnlyList<ImagePullState>> GetImagePullsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<ImagePullState>>("api/v1/images/pulls", cancellationToken);

    /// <summary>Starts a pull the agent owns and returns at once; one already running is joined.</summary>
    public Task<ImagePullState> StartImagePullAsync(string reference, bool allTags = false, CancellationToken cancellationToken = default) =>
        PostJsonAsync<PullImageRequest, ImagePullState>("api/v1/images/pulls", new PullImageRequest(reference, allTags), cancellationToken);

    public Task<ImagePullLog> GetImagePullLogAsync(string image, CancellationToken cancellationToken = default) =>
        GetAsync<ImagePullLog>($"api/v1/images/pulls/log?image={Escape(image)}", cancellationToken);

    public Task<CancelImagePullResult> CancelImagePullAsync(string image, CancellationToken cancellationToken = default) =>
        PostJsonAsync<PullImageRequest, CancelImagePullResult>("api/v1/images/pulls/cancel", new PullImageRequest(image), cancellationToken);

    /// <summary>Forgets a pull that failed or was cancelled, so its row goes for every client; 409 while it is still running.</summary>
    public Task DismissImagePullAsync(string image, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/images/pulls?image={Escape(image)}", cancellationToken);

    public Task<BuildJob> StartImageBuildAsync(BuildImageRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<BuildImageRequest, BuildJob>("api/v1/images/build", request, cancellationToken);

    public Task<BuildJob> GetImageBuildAsync(string job, CancellationToken cancellationToken = default) =>
        GetAsync<BuildJob>($"api/v1/images/build/{Escape(job)}", cancellationToken);

    public Task CancelImageBuildAsync(string job, CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/images/build/{Escape(job)}/cancel", cancellationToken);

    /// <summary>Uploads an image archive for <c>wslc import</c>; <paramref name="image"/> names the result.</summary>
    public async Task ImportImageAsync(Stream archive, string fileName, string image = "", CancellationToken cancellationToken = default)
    {
        using var response = await PostFileAsync($"api/v1/images/import?image={Escape(image)}", archive, fileName, cancellationToken);
    }

    /// <summary>Uploads an image archive for <c>wslc load</c>.</summary>
    public async Task<LoadImagesResult> LoadImagesAsync(Stream archive, string fileName, CancellationToken cancellationToken = default)
    {
        using var response = await PostFileAsync("api/v1/images/load", archive, fileName, cancellationToken);
        return await response.Content.ReadFromJsonAsync<LoadImagesResult>(cancellationToken)
            ?? throw new AgentApiException((int)response.StatusCode, "Empty answer");
    }

    public Task PushImageAsync(string reference, bool allTags = false, CancellationToken cancellationToken = default) =>
        PostJsonAsync("api/v1/images/push", new PushImageRequest(reference, allTags), cancellationToken);

    /// <summary>Tags the image as a version in a registry and starts its push (and <c>latest</c>'s); returns the pushes started.</summary>
    public Task<IReadOnlyList<ImagePullState>> PublishImageAsync(PublishImageRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<PublishImageRequest, IReadOnlyList<ImagePullState>>("api/v1/images/publish", request, cancellationToken);

    public Task<IReadOnlyList<ImagePullState>> GetImagePushesAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<ImagePullState>>("api/v1/images/pushes", cancellationToken);

    public Task<ImagePullLog> GetImagePushLogAsync(string image, CancellationToken cancellationToken = default) =>
        GetAsync<ImagePullLog>($"api/v1/images/pushes/log?image={Escape(image)}", cancellationToken);

    public Task<CancelImagePullResult> CancelImagePushAsync(string image, CancellationToken cancellationToken = default) =>
        PostJsonAsync<PushImageRequest, CancelImagePullResult>("api/v1/images/pushes/cancel", new PushImageRequest(image), cancellationToken);

    /// <summary>A tar archive written on the agent's machine; a bare name goes to that user's Downloads.</summary>
    public Task<SavedImage> SaveImageAsync(string reference, string output, CancellationToken cancellationToken = default) =>
        PostJsonAsync<SaveImageRequest, SavedImage>("api/v1/images/save", new SaveImageRequest(reference, output), cancellationToken);

    /// <summary>A temporary container of the image whose files the container files calls browse; close it with <see cref="CloseImageFilesAsync"/>.</summary>
    public Task<FilesSession> OpenImageFilesAsync(string reference, CancellationToken cancellationToken = default) =>
        PostJsonAsync<ImageFilesRequest, FilesSession>("api/v1/images/files-session", new ImageFilesRequest(reference), cancellationToken);

    public Task CloseImageFilesAsync(string container, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/images/files-session/{Escape(container)}", cancellationToken);

    public Task PruneImagesAsync(CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/images/prune", cancellationToken);

    // Volumes

    public async Task<VolumeListResponse> GetVolumesAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<VolumeListResponse>("api/v1/volumes", cancellationToken)
        ?? new VolumeListResponse([], 0, 0, 0);

    public Task CreateVolumeAsync(CreateVolumeRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync("api/v1/volumes", request, cancellationToken);

    public Task RemoveVolumeAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/volumes/{Escape(name)}", cancellationToken);

    public Task<VolumeInspect> GetVolumeInspectAsync(string name, CancellationToken cancellationToken = default) =>
        GetAsync<VolumeInspect>($"api/v1/volumes/{Escape(name)}/inspect", cancellationToken);

    public Task<VolumeUsers> GetVolumeUsersAsync(string name, CancellationToken cancellationToken = default) =>
        GetAsync<VolumeUsers>($"api/v1/volumes/{Escape(name)}/containers", cancellationToken);

    /// <summary>A helper container with the volume mounted at the session's root; close it with <see cref="CloseVolumeFilesAsync"/>.</summary>
    public Task<FilesSession> OpenVolumeFilesAsync(string name, CancellationToken cancellationToken = default) =>
        PostJsonAsync<object?, FilesSession>($"api/v1/volumes/{Escape(name)}/files-session", null, cancellationToken);

    public Task CloseVolumeFilesAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/volumes/{Escape(name)}/files-session", cancellationToken);

    public Task PruneVolumesAsync(CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/volumes/prune", cancellationToken);

    /// <summary>The volume packed into a <c>.tar.gz</c> in its backup folder, or <paramref name="folder"/>; <paramref name="stop"/>, the user agreed to stop what runs; returns at once, the agent runs it.</summary>
    public Task<BackupJob> BackupVolumeAsync(string name, bool stop = false, string folder = "", CancellationToken cancellationToken = default) =>
        PostJsonAsync<BackupVolumeRequest, BackupJob>($"api/v1/volumes/{Escape(name)}/backup", new BackupVolumeRequest(folder, stop), cancellationToken);

    /// <summary>A backup put back into a volume, created when it is not there; returns at once, the agent runs it.</summary>
    public Task<BackupJob> RestoreVolumeAsync(string file, string volume, CancellationToken cancellationToken = default) =>
        PostJsonAsync<RestoreVolumeRequest, BackupJob>("api/v1/volumes/restore", new RestoreVolumeRequest(file, volume), cancellationToken);

    /// <summary>The folder every kind of backup's default starts from.</summary>
    public Task<BackupBaseFolder> GetBackupBaseAsync(CancellationToken cancellationToken = default) =>
        GetAsync<BackupBaseFolder>("api/v1/backup-base", cancellationToken);

    public Task<BackupBaseFolder> SaveBackupBaseAsync(BackupBaseFolder folder, CancellationToken cancellationToken = default) =>
        PostJsonAsync<BackupBaseFolder, BackupBaseFolder>("api/v1/backup-base", folder, cancellationToken, HttpMethod.Put);

    // Every kind of backup, by its kind ("volume", "container"): /api/v1/{kind}-backups.

    /// <summary>The backups and restores under way or just ended, every backup of the history and where they go.</summary>
    public Task<BackupList> GetBackupsAsync(string kind, CancellationToken cancellationToken = default) =>
        GetAsync<BackupList>($"api/v1/{kind}-backups", cancellationToken);

    /// <summary>Where backups go: the default folder, the folder of all of them, each one's own.</summary>
    public Task<BackupSettings> GetBackupSettingsAsync(string kind, CancellationToken cancellationToken = default) =>
        GetAsync<BackupSettings>($"api/v1/{kind}-backups/settings", cancellationToken);

    public Task<BackupSettings> SaveBackupSettingsAsync(string kind, BackupSettings settings, CancellationToken cancellationToken = default) =>
        PostJsonAsync<BackupSettings, BackupSettings>($"api/v1/{kind}-backups/settings", settings, cancellationToken, HttpMethod.Put);

    /// <summary>What a backup of <paramref name="name"/> would do as its settings stand: what it holds (<paramref name="what"/>, else its settings'), the running containers it stops, whether its settings stop them.</summary>
    public Task<BackupPreview> GetBackupPreviewAsync(string kind, string name, string what = "", CancellationToken cancellationToken = default) =>
        GetAsync<BackupPreview>($"api/v1/{kind}-backups/preview?name={Escape(name)}{(what.Length > 0 ? $"&what={Escape(what)}" : "")}", cancellationToken);

    /// <summary>The lines of <paramref name="name"/>'s backups and restores, or of all of them when it is empty, each said by its name; the oldest first.</summary>
    public Task<IReadOnlyList<string>> GetBackupLogAsync(string kind, string name = "", CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<string>>(name.Length > 0 ? $"api/v1/{kind}-backups/log?name={Escape(name)}" : $"api/v1/{kind}-backups/log", cancellationToken);

    /// <summary>One container's backup of a project's deleted, from the disk and its history; the project's backup no longer holds it.</summary>
    public Task DeleteProjectBackupMemberAsync(string path, string member, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/project-backups/history/member?path={Escape(path)}&member={Escape(member)}", cancellationToken);

    /// <summary>A backup of the history deleted, its file or its folder with it; a project's, each of its containers' backups with it.</summary>
    public Task DeleteBackupAsync(string kind, string path, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/{kind}-backups/history?path={Escape(path)}", cancellationToken);

    public Task<BackupJob> GetBackupJobAsync(string kind, string id, CancellationToken cancellationToken = default) =>
        GetAsync<BackupJob>($"api/v1/{kind}-backups/{Escape(id)}", cancellationToken);

    public Task CancelBackupJobAsync(string kind, string id, CancellationToken cancellationToken = default) =>
        PostAsync($"api/v1/{kind}-backups/{Escape(id)}/cancel", cancellationToken);

    public Task DismissBackupJobAsync(string kind, string id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/{kind}-backups/{Escape(id)}", cancellationToken);

    // Networks

    public async Task<NetworkListResponse> GetNetworksAsync(CancellationToken cancellationToken = default) =>
        await http.GetFromJsonAsync<NetworkListResponse>("api/v1/networks", cancellationToken)
        ?? new NetworkListResponse([], 0, 0, 0);

    public Task CreateNetworkAsync(CreateNetworkRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync("api/v1/networks", request, cancellationToken);

    public Task ConnectNetworkAsync(string network, string container, string ip = "", CancellationToken cancellationToken = default) =>
        PostJsonAsync($"api/v1/networks/{Escape(network)}/connect", new NetworkContainerRequest(container, ip), cancellationToken);

    public Task DisconnectNetworkAsync(string network, string container, CancellationToken cancellationToken = default) =>
        PostJsonAsync($"api/v1/networks/{Escape(network)}/disconnect", new NetworkContainerRequest(container), cancellationToken);

    public Task RemoveNetworkAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/v1/networks/{Escape(name)}", cancellationToken);

    public Task<NetworkTopology> GetNetworkTopologyAsync(CancellationToken cancellationToken = default) =>
        GetAsync<NetworkTopology>("api/v1/networks/topology", cancellationToken);

    public Task<NetworkDetails> GetNetworkDetailsAsync(string name, CancellationToken cancellationToken = default) =>
        GetAsync<NetworkDetails>($"api/v1/networks/{Escape(name)}/details", cancellationToken);

    public Task<RecreateNetworkResult> RecreateNetworkAsync(string source, CreateNetworkRequest request, CancellationToken cancellationToken = default) =>
        PostJsonAsync<CreateNetworkRequest, RecreateNetworkResult>($"api/v1/networks/{Escape(source)}/recreate", request, cancellationToken);

    public Task PruneNetworksAsync(CancellationToken cancellationToken = default) =>
        PostAsync("api/v1/networks/prune", cancellationToken);

    // Plumbing

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private static string Flag(bool value) => value ? "true" : "false";

    private Task PostAsync(string path, CancellationToken cancellationToken) => SendAsync(HttpMethod.Post, path, cancellationToken);

    /// <summary>A file as the multipart <c>file</c> field; the caller reads and disposes the answer.</summary>
    private async Task<HttpResponseMessage> PostFileAsync(string path, Stream content, string fileName, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        using var file = new StreamContent(content);
        form.Add(file, "file", fileName);
        var response = await http.PostAsync(path, form, cancellationToken);
        try
        {
            await EnsureSuccessAsync(response, cancellationToken);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>Body-less request; a problem-details error becomes an <see cref="AgentApiException"/> carrying its detail.</summary>
    private async Task SendAsync(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private async Task PostJsonAsync<TBody>(string path, TBody body, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(path, body, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private async Task PutJsonAsync<TBody>(string path, TBody body, CancellationToken cancellationToken)
    {
        using var response = await http.PutAsJsonAsync(path, body, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>A POST with a body and an answer; a problem-details error becomes an <see cref="AgentApiException"/>.</summary>
    private async Task<TResult> PostJsonAsync<TBody, TResult>(string path, TBody body, CancellationToken cancellationToken, HttpMethod? method = null)
    {
        using var response = method is null || method == HttpMethod.Post
            ? await http.PostAsJsonAsync(path, body, cancellationToken)
            : await http.PutAsJsonAsync(path, body, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TResult>(cancellationToken)
            ?? throw new AgentApiException((int)response.StatusCode, "Empty answer");
    }

    /// <summary>A GET whose failure carries the problem detail (GetFromJsonAsync would only say the status).</summary>
    private Task<TResult> GetAsync<TResult>(string path, CancellationToken cancellationToken) =>
        ReadAsync<TResult>(HttpMethod.Get, path, cancellationToken);

    /// <summary>A DELETE that answers with a body, such as a count of what went.</summary>
    private Task<TResult> DeleteAsync<TResult>(string path, CancellationToken cancellationToken) =>
        ReadAsync<TResult>(HttpMethod.Delete, path, cancellationToken);

    /// <summary>A body-less request with an answer; a problem-details error becomes an <see cref="AgentApiException"/>.</summary>
    private async Task<TResult> ReadAsync<TResult>(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TResult>(cancellationToken)
            ?? throw new AgentApiException((int)response.StatusCode, "Empty answer");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "text/html")
        {
            // An agent older than this client answers a route it does not know
            // with the application's page, not with 404 (a new Windows client on a 0.2.15 agent failed
            // with "'<' is an invalid start of a value" in Settings).
            throw new AgentApiException(404,
                "The agent does not know this request: it is older than this client. Update the agent.");
        }

        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string detail;
        Dictionary<string, string>? fields = null;
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsBody>(cancellationToken);
            detail = problem?.Detail ?? problem?.Title ?? response.ReasonPhrase ?? response.StatusCode.ToString();
            fields = problem?.Fields;
        }
        catch (Exception)
        {
            detail = response.ReasonPhrase ?? response.StatusCode.ToString();
        }

        throw new AgentApiException((int)response.StatusCode, detail, fields);
    }

    /// <summary>The agent's problem details: <c>fields</c> is the launch form's fields a failed launch is about.</summary>
    private sealed record ProblemDetailsBody(string? Title, string? Detail, Dictionary<string, string>? Fields);
}
