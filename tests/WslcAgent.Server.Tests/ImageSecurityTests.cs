using System.Formats.Tar;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WslcAgent.ApiClient;
using WslcAgent.ApiClient.Contracts;
using WslcAgent.Server.Images;
using WslcAgent.Server.Wslc;

namespace WslcAgent.Server.Tests;

/// <summary>
/// The check after a build: a check that stopped blocking would go unnoticed
/// until a vulnerable library ran, so the blocking is what is tested, with
/// the image's exported files and OSV.dev scripted.
/// </summary>
public sealed class ImageSecurityTests
{
    private static readonly (string Name, string Version)[] Libraries = [("flask", "3.0.2"), ("requests", "2.32.3")];

    [Fact]
    public async Task A_moderate_vulnerability_stops_the_build_naming_the_version_that_fixes_it()
    {
        var (security, _) = Make(ImageSecurityPolicy.Block);
        var lines = new List<string>();

        var stopped = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            security.GuardAsync(["app:1"], (level, text) => lines.Add($"{level} {text}"), CancellationToken.None));

        Assert.StartsWith("1 package with a vulnerability moderate or worse", stopped.Message, StringComparison.Ordinal);
        Assert.Contains("WARNING app:1: flask 3.0.2, moderate: GHSA-test-0001 (CVE-2026-0001), fixed in 3.0.3", lines);
        Assert.Contains("ERROR app:1: flask 3.0.2: 1 vulnerability moderate or worse, the worst moderate; 3.0.3 fixes it.", lines);
        Assert.DoesNotContain(lines, line => line.Contains("requests", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_new_container_of_an_image_built_here_is_refused_and_of_a_pulled_one_only_said()
    {
        var built = Launching(repoDigests: "[]");
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => built.GuardLaunchAsync("app:1", CancellationToken.None));
        Assert.Contains("app:1: flask 3.0.2: 1 vulnerability moderate or worse, the worst moderate; 3.0.3 fixes it.", refused.Message);

        var pulled = Launching(repoDigests: """["ghcr.io/x/app@sha256:abc"]""");
        var notes = await pulled.GuardLaunchAsync("app:1", CancellationToken.None);
        Assert.Contains(notes, note => note.Contains("comes from a registry", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_check_marks_the_image_and_its_containers_read_it_by_name_and_tag()
    {
        var marks = new ImageMarks(Options.Create(new WslcOptions { DataDirectory = TestHost.TempDataDirectory() }), NullLogger<ImageMarks>.Instance);
        await Launching(repoDigests: "[]", marks).ReportAsync("app:1");

        var mark = marks.Of("app:1");
        Assert.NotNull(mark);
        Assert.Equal("moderate", mark.Worst);
        Assert.True(mark.Refused);

        ContainerSummary Of(string image) => new("c1", "web", image, "running", "Up", "", "", "", [], "", "", "", "");
        var rows = marks.AnnotateContainers([Of("app:1"), Of("app:2")]);
        Assert.Equal("moderate", rows[0].ImageWorst);
        Assert.True(rows[0].ImageRefused);
        Assert.Equal("", rows[1].ImageWorst);

        var images = marks.Annotate([new ImageSummary("2", "app", "1", "app:1", "", "", "", null, true)]);
        Assert.Equal("moderate", Assert.Single(images).ImageWorst);
    }

    [Fact]
    public async Task The_report_lists_every_library_and_says_a_built_image_is_refused()
    {
        var report = await Launching(repoDigests: "[]").ReportAsync("app:1");

        Assert.True(report.Built);
        Assert.True(report.Refused);
        Assert.Equal(["flask", "requests"], report.Packages.Select(p => p.Name));
        Assert.Equal("GHSA-test-0001", Assert.Single(report.Vulnerabilities).Advisory);

        Assert.False((await Launching(repoDigests: """["ghcr.io/x/app@sha256:abc"]""").ReportAsync("app:1")).Refused);
    }

    [Fact]
    public async Task An_accepted_vulnerability_no_version_fixes_is_said_and_neither_marks_nor_refuses()
    {
        var marks = new ImageMarks(Options.Create(new WslcOptions { DataDirectory = TestHost.TempDataDirectory() }), NullLogger<ImageMarks>.Instance);
        var security = Launching(repoDigests: "[]", marks, Accepting(), fixPublished: false);

        var report = await security.ReportAsync("app:1");

        var accepted = Assert.Single(report.Vulnerabilities);
        Assert.Equal("", accepted.FixedIn);
        Assert.Equal("only its client is used", accepted.Accepted?.Reason);
        Assert.False(report.Refused);
        Assert.Empty(report.Remedies);
        Assert.Equal("", marks.Of("app:1")?.Worst ?? "");
        Assert.Empty(await security.GuardLaunchAsync("app:1", CancellationToken.None));
    }

    [Fact]
    public async Task An_acceptance_stops_counting_once_a_version_fixes_it()
    {
        var security = Launching(repoDigests: "[]", acceptances: Accepting(), fixPublished: true);

        var report = await security.ReportAsync("app:1");

        Assert.Null(Assert.Single(report.Vulnerabilities).Accepted);
        Assert.True(report.Refused);
        await Assert.ThrowsAsync<InvalidOperationException>(() => security.GuardLaunchAsync("app:1", CancellationToken.None));
    }

    /// <summary>flask's GHSA-test-0001 accepted for every version of app.</summary>
    private static ImageAcceptanceStore Accepting()
    {
        var store = new ImageAcceptanceStore(Options.Create(new WslcOptions { DataDirectory = TestHost.TempDataDirectory() }));
        store.Accept(new AcceptImageVulnerability("app:7", "PyPI", "Flask", "GHSA-test-0001", "only its client is used"), "test");
        return store;
    }

    /// <summary>The check before a container: app:1 on the machine, built here when it has no digest.</summary>
    private static ImageSecurity Launching(string repoDigests, ImageMarks? marks = null, ImageAcceptanceStore? acceptances = null, bool fixPublished = true)
    {
        var runner = Exporting(Libraries)
            .Answer("image inspect app:1", $$"""[{"Id": "sha256:{{repoDigests.Length}}", "RepoDigests": {{repoDigests}}}]""");
        return new ImageSecurity(runner, new HttpClient(new Osv(fixPublished)), Store(ImageSecurityPolicy.Block), NullLogger<ImageSecurity>.Instance,
            marks: marks, acceptances: acceptances);
    }

    [Fact]
    public void An_advisory_with_no_severity_is_scored_by_its_cvss_vector()
    {
        // A PYSEC advisory of black, 9.8, and one 7.5; a scope-changed 6.1; ecdsa's 7.4.
        Assert.Equal("critical", ImageSecurity.CvssSeverity("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:H/I:H/A:H"));
        Assert.Equal("high", ImageSecurity.CvssSeverity("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:N/I:H/A:N"));
        Assert.Equal("moderate", ImageSecurity.CvssSeverity("CVSS:3.1/AV:N/AC:L/PR:N/UI:R/S:C/C:L/I:L/A:N"));
        Assert.Equal("high", ImageSecurity.CvssSeverity("CVSS:3.1/AV:N/AC:H/PR:N/UI:N/S:U/C:H/I:H/A:N"));
        Assert.Equal("unknown", ImageSecurity.CvssSeverity("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:N/I:N/A:N"));
        Assert.Equal("unknown", ImageSecurity.CvssSeverity("not a vector"));
    }

    [Fact]
    public void What_is_left_says_whether_a_patch_can_mend_more()
    {
        ImageAdvisory[] unfixed =
        [
            new("curl", "8.14.1-2+deb13u7", "DEBIAN-CVE-1", "", "critical", "", "", "Debian:13"),
            new("curl", "8.14.1-2+deb13u7", "DEBIAN-CVE-2", "", "high", "", "", "Debian:13"),
            new("ecdsa", "0.19.2", "GHSA-1", "", "high", "", ""),
        ];

        var left = ImageRemedies.WhatIsLeft(unfixed);
        Assert.StartsWith("Nothing left has a fix published", left);
        Assert.Contains("2 vulnerabilities in system packages, which Debian has not fixed yet", left);
        Assert.Contains("ecdsa", left);

        Assert.StartsWith("Still with a fix published: 0 system packages and 1 Python library",
            ImageRemedies.WhatIsLeft([.. unfixed, new ImageAdvisory("pillow", "12.3.0", "GHSA-2", "", "high", "13.0.0", "")]));
        Assert.Equal("", ImageRemedies.WhatIsLeft([]));
    }

    [Fact]
    public void The_image_s_requirements_are_told_what_to_say_instead()
    {
        Installed[] files = [new(Installed.RequirementsFile, "/backend/requirements.txt", "pillow==12.2.0\r\npython-jose[cryptography]==3.5.0  # auth\n-r base.txt\nfastapi\n")];
        ImageVulnerability[] found =
        [
            new("Pillow", "12.2.0", "GHSA-1", "", "high", "12.3.0", ""), new("pillow", "12.2.0", "GHSA-2", "", "moderate", "13.0.0", ""),
            new("python-jose", "3.5.0", "GHSA-3", "", "critical", "", ""),
        ];

        var said = ImageSecurity.Requirements(files, found);

        // Every library line, the vulnerable ones with what to say instead; an option (-r) names none.
        Assert.Equal(["pillow", "python-jose[cryptography]", "fastapi"], said.Select(line => line.Library));
        Assert.Equal(("pillow==12.2.0", "pillow>=13.0.0", true), (said[0].Line, said[0].Suggested, said[0].Vulnerable));
        Assert.Equal(("python-jose[cryptography]==3.5.0", "", true), (said[1].Line, said[1].Suggested, said[1].Vulnerable));
        Assert.Contains("take it out", said[1].Note);
        Assert.False(said[2].Vulnerable);
    }

    [Fact]
    public void A_library_s_environment_is_read_from_where_it_is_installed()
    {
        Assert.Equal("/opt/venv-a0/bin/python3.12", ImageSecurity.PythonOf("opt/venv-a0/lib/python3.12/site-packages/fastapi-0.115.0.dist-info/METADATA"));
        Assert.Equal("/opt/pyenv/versions/3.12.4/bin/python3.12", ImageSecurity.PythonOf("opt/pyenv/versions/3.12.4/lib/python3.12/site-packages/pip-24.0.dist-info/METADATA"));
        Assert.Equal("/usr/local/bin/python3.12", ImageSecurity.PythonOf("usr/local/lib/python3.12/site-packages/flask-3.0.2.dist-info/METADATA"));
        // What a system's pip put in /usr/local is the system's Python's own.
        Assert.Equal("/usr/bin/python3.13", ImageSecurity.PythonOf("usr/local/lib/python3.13/dist-packages/rich-13.7.1.dist-info/METADATA"));
        Assert.Null(ImageSecurity.PythonOf("root/.cache/uv/archive-v0/x/rich-13.7.1.dist-info/METADATA"));
    }

    [Fact]
    public void A_build_for_one_variant_is_installed_from_its_own_index()
    {
        // torch 2.4.0+cpu from PyPI would come back built for CUDA, gigabytes of NVIDIA libraries with it.
        Assert.Equal("https://download.pytorch.org/whl/cpu", ImagePatches.IndexOf("torch", "cpu"));
        Assert.Equal("", ImagePatches.IndexOf("numpy", "cpu"));
        var environment = new PythonEnvironment("/opt/venv-a0/bin/python3.12", true, ["torch", "torchvision"],
            [new PythonBuild("torch", "2.4.0+cpu", "https://download.pytorch.org/whl/cpu"), new PythonBuild("torchvision", "0.19.0+cpu", "https://download.pytorch.org/whl/cpu")]);
        Assert.Equal(" --extra-index-url https://download.pytorch.org/whl/cpu --index-strategy unsafe-best-match", environment.Sources);
    }

    [Fact]
    public void A_patch_is_tried_by_its_own_uv_lines_alone_and_says_what_they_would_change()
    {
        Assert.Equal(new[] { "pip", "install", "--no-cache", "--python", "/opt/venv-a0/bin/python3.12", "flask[async]" },
            PatchDryRuns.Words("uv pip install --no-cache --python /opt/venv-a0/bin/python3.12 \"flask[async]\""));
        // Never a shell: anything else is refused before a container is made.
        Assert.Throws<ArgumentException>(() => PatchDryRuns.Words("uv pip install x; rm -rf /"));
        Assert.Throws<ArgumentException>(() => PatchDryRuns.Words("apt-get install x"));

        var (changes, warnings) = PatchDryRuns.Changes(["- torch==2.4.0+cpu", "+ torch==2.14.1", "+ nvidia-cudnn-cu12==9.1.0", "- six==1.0"]);
        Assert.Equal(new[] { "torch 2.4.0+cpu → 2.14.1", "new: nvidia-cudnn-cu12 9.1.0", "out: six 1.0" }, changes);
        Assert.Equal(3, warnings.Count);
    }

    [Fact]
    public void A_patch_upgrades_the_system_and_runs_the_user_s_commands_under_a_patched_tag()
    {
        Installed[] alpine = [new("Alpine:v3.24", "apk-tools", "3.0.8-r0"), new("Alpine:v3.24", "zlib", "1.3.2-r0")];
        ImageVulnerability[] zlib = [new("zlib", "1.3.2-r0", "ALPINE-CVE-2026-85091", "CVE-2026-85091", "high", "1.3.2-r1", "", "Alpine:v3.24")];
        ImageVulnerability[] black = [new("black", "23.1", "PYSEC-1", "", "high", "24.3", ""), new("black", "23.1", "GHSA-2", "", "moderate", "24.10", "")];
        Assert.Equal("alpine:latest-patched", ImagePatches.Named("alpine:latest"));
        Assert.Equal("alpine:latest-patched", ImagePatches.Named("alpine:latest-patched"));

        // A container's patch is its own, named after it; of a patch, it is the patch of the image that one was made from.
        Assert.Equal("alpine:latest-patched-desarrollo", ImageReference.PatchedFor("alpine:latest", "Desarrollo"));
        Assert.Equal("alpine:latest-patched-web", ImageReference.PatchedFor("alpine:latest-patched", "web"));
        Assert.Equal("alpine:latest-patched-web", ImageReference.PatchedFor("alpine:latest-patched-other", "web"));
        Assert.True(ImageReference.IsPatched("alpine:latest-patched-web"));
        Assert.Equal("alpine:latest", ImageReference.Unpatched("alpine:latest-patched-web"));
        Assert.Equal("alpine:latest-patched-web", ImagePatches.Named("alpine:latest-patched-web"));
        Assert.False(ImageReference.IsPatched("app:1.0-patchedup"));
        Assert.Equal("apk upgrade --no-cache", ImagePatches.SystemUpgrade(alpine, zlib));
        // No manager (distroless) or no fix published: no system upgrade; the user's commands are left.
        Assert.Equal("", ImagePatches.SystemUpgrade([alpine[1]], zlib));
        Assert.Equal("", ImagePatches.SystemUpgrade(alpine, [zlib[0] with { FixedIn = "" }]));

        // The highest fix of each library, always by uv, into the python3 the image runs (a venv with no pip in it too).
        var fixes = ImageSecurity.PythonFixes(black);
        Assert.Equal(["black>=24.10"], fixes);
        // Each library raised in the environment it is in, read from the image; a system's Python told to let it.
        PythonEnvironment[] environments = [new("/opt/venv-a0/bin/python3.12", true, ["black", "fastapi"]), new("/usr/bin/python3.13", false, ["requests"])];
        Assert.Equal("uv pip install --no-cache --no-build --python /opt/venv-a0/bin/python3.12 \"black>=24.10\"", ImagePatches.PythonInstall(fixes, environments));
        Assert.Equal("uv pip install --no-cache --no-build --python /usr/bin/python3.13 --break-system-packages \"requests>=2.33\"", ImagePatches.PythonInstall(["requests>=2.33"], environments));
        // A requirements file goes where most of its libraries are; one whose libraries are nowhere has none.
        Assert.Equal("/opt/venv-a0/bin/python3.12", PythonEnvironment.Of(environments, ["FastAPI", "black", "requests"])?.Python);
        Assert.Null(PythonEnvironment.Of(environments, ["virtualenv"]));
        // uv brought in only for an image that does not carry it.
        Assert.Equal($"COPY --from={ImagePatches.UvImage} /uv /usr/local/bin/uv", ImagePatches.UvSetup(carriesUv: false));
        Assert.Equal("", ImagePatches.UvSetup(carriesUv: true));

        Assert.Equal("FROM alpine:latest\nUSER root\nRUN apk upgrade --no-cache\n", ImagePatches.Dockerfile("alpine:latest", "apk upgrade --no-cache", [], ""));
        Assert.Equal("FROM web:1\nUSER root\nRUN pip install -U black\nRUN echo done\nUSER app\n",
            ImagePatches.Dockerfile("web:1", "", ImagePatches.Commands("pip install -U black\n\n  RUN echo done  \n"), "app"));
    }

    [Fact]
    public void The_kernel_is_not_a_container_s_to_check()
    {
        List<Installed> packages = [new("Debian:13", "linux", "6.12.111-1"), new("Ubuntu:24.04", "linux", "6.8.0-1"), new("Debian:13", "openssl", "3.5.4-1"), new("Alpine:v3.24", "linux-headers", "6.16.12-r0")];
        Assert.Equal(["openssl", "linux-headers"], ImageSecurity.WithoutKernel(packages)!.Select(p => p.Name));
        Assert.Null(ImageSecurity.WithoutKernel(null));
    }

    [Fact]
    public void What_debian_calls_unimportant_is_left_out_as_debian_leaves_it()
    {
        var advisory = System.Text.Json.Nodes.JsonNode.Parse("""
            {"id": "DEBIAN-CVE-2017-13716", "affected": [
              {"package": {"name": "binutils", "ecosystem": "Debian:12"}, "ecosystem_specific": {"urgency": "unimportant"}},
              {"package": {"name": "binutils", "ecosystem": "Debian:13"}, "ecosystem_specific": {"urgency": "low"}}]}
            """);
        Assert.True(ImageSecurity.Unimportant(advisory, new Installed("Debian:12", "binutils", "2.40-2")));
        Assert.False(ImageSecurity.Unimportant(advisory, new Installed("Debian:13", "binutils", "2.44-3")));
        Assert.False(ImageSecurity.Unimportant(advisory, new Installed("Ubuntu:24.04", "binutils", "2.42-4")));
    }

    [Fact]
    public void The_distribution_s_own_rating_rules_over_nvd_s_score()
    {
        // cjson's CVE-2025-57052: 9.8 at NVD, medium for Ubuntu, fixed only in Ubuntu Pro on 24.04.
        var cjson = System.Text.Json.Nodes.JsonNode.Parse("""
            {"id": "UBUNTU-CVE-2025-57052",
             "severity": [{"type": "CVSS_V3", "score": "CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:H/I:H/A:H"}, {"type": "Ubuntu", "score": "medium"}],
             "affected": [
              {"package": {"name": "cjson", "ecosystem": "Ubuntu:22.04:LTS"}, "ranges": [{"events": [{"introduced": "0"}, {"fixed": "1.7.15-1ubuntu0.1"}]}]},
              {"package": {"name": "cjson", "ecosystem": "Ubuntu:Pro:24.04:LTS"}, "ranges": [{"events": [{"introduced": "0"}, {"fixed": "1.7.17-1ubuntu0.1~esm3"}]}]}]}
            """);
        var noble = new Installed("Ubuntu:24.04", "cjson", "1.7.17-1");
        Assert.Equal("moderate", ImageSecurity.DistributionSeverity(cjson, noble));
        Assert.Equal("1.7.17-1ubuntu0.1~esm3", ImageSecurity.UbuntuProFix(cjson, noble));
        Assert.Equal("", ImageSecurity.UbuntuProFix(cjson, new Installed("Ubuntu:22.04", "cjson", "1.7.15-1")));

        var negligible = System.Text.Json.Nodes.JsonNode.Parse("""{"id": "UBUNTU-CVE-2016-20013", "severity": [{"type": "Ubuntu", "score": "negligible"}]}""");
        Assert.True(ImageSecurity.Unimportant(negligible, new Installed("Ubuntu:24.04", "glibc", "2.39-0ubuntu8.9")));

        // Debian rates on its own release; "not yet assigned" is no rating, and Alpine gives none: NVD's score is used.
        var debian = System.Text.Json.Nodes.JsonNode.Parse("""
            {"id": "DEBIAN-CVE-1", "affected": [
              {"package": {"name": "curl", "ecosystem": "Debian:12"}, "ecosystem_specific": {"urgency": "low"}},
              {"package": {"name": "curl", "ecosystem": "Debian:13"}, "ecosystem_specific": {"urgency": "not yet assigned"}}]}
            """);
        Assert.Equal("low", ImageSecurity.DistributionSeverity(debian, new Installed("Debian:12", "curl", "7.88.1-10")));
        Assert.Equal("unknown", ImageSecurity.DistributionSeverity(debian, new Installed("Debian:13", "curl", "8.14.1-2")));
        Assert.Equal("unknown", ImageSecurity.DistributionSeverity(debian, new Installed("Alpine:v3.22", "curl", "8.14.1-r0")));

        var left = ImageRemedies.WhatIsLeft([new("cjson", "1.7.17-1", "UBUNTU-CVE-2025-57052", "", "moderate", "", "", "Ubuntu:24.04", "1.7.17-1ubuntu0.1~esm3")]);
        Assert.Contains("1 of them, in 1 package, is fixed only in Ubuntu Pro", left);
    }

    [Fact]
    public void A_cvss_4_vector_scores_as_nvd_scores_it()
    {
        // Alpine's zlib advisory, which gives only this vector: 8.3 at NVD.
        Assert.Equal(8.3, Cvss4.Score("CVSS:4.0/AV:N/AC:H/AT:N/PR:N/UI:N/VC:N/VI:H/VA:H/SC:N/SI:N/SA:N"));
        Assert.Equal("high", ImageSecurity.CvssSeverity("CVSS:4.0/AV:N/AC:H/AT:N/PR:N/UI:N/VC:N/VI:H/VA:H/SC:N/SI:N/SA:N/E:X/CR:X/IR:X/AR:X"));
        // 5.65 in floating point is 5.6499999: NVD says 5.7.
        Assert.Equal(5.7, Cvss4.Score("CVSS:4.0/AV:L/AC:H/AT:P/PR:H/UI:N/VC:H/VI:L/VA:N/SC:N/SI:N/SA:N"));
        Assert.Equal(10.0, Cvss4.Score("CVSS:4.0/AV:N/AC:L/AT:N/PR:N/UI:N/VC:H/VI:H/VA:H/SC:H/SI:H/SA:H"));
        Assert.Equal("unknown", ImageSecurity.CvssSeverity("CVSS:4.0/AV:N/AC:L/AT:N/PR:N/UI:N/VC:N/VI:N/VA:N/SC:N/SI:N/SA:N"));
        Assert.Null(Cvss4.Score("CVSS:4.0/AV:N/AC:L"));
    }

    [Fact]
    public void A_library_is_raised_to_its_highest_fix_or_replaced_when_one_has_none()
    {
        ImageVulnerability Found(string severity, string fixedIn, string advisory = "GHSA-x") =>
            new("pypdf", "4.0.2", advisory, "", severity, fixedIn, "");

        Assert.Equal("img: pypdf 4.0.2: 3 vulnerabilities moderate or worse, the worst high; 6.19.0 fixes them all.",
            ImageSecurity.Remedy("img", [Found("moderate", "6.9.2"), Found("high", "6.19.0"), Found("moderate", "6.10.0")]));
        Assert.Equal("img: pypdf 4.0.2: 2 vulnerabilities moderate or worse, the worst critical; no version fixes GHSA-none yet: replace it.",
            ImageSecurity.Remedy("img", [Found("moderate", "6.9.2"), Found("critical", "", "GHSA-none")]));
    }

    [Fact]
    public void A_library_whose_worst_is_high_or_critical_is_shown_as_an_error()
    {
        ImageVulnerability Found(string severity) => new("pypdf", "4.0.2", "GHSA-x", "", severity, "6.19.0", "");

        Assert.Equal("ERROR", ImageRemedies.LevelOfLine(ImageSecurity.Remedy("img", [Found("high")])));
        Assert.Equal("ERROR", ImageRemedies.LevelOfLine(ImageSecurity.Remedy("img", [Found("critical")])));
        Assert.Equal("WARNING", ImageRemedies.LevelOfLine(ImageSecurity.Remedy("img", [Found("moderate")])));
        Assert.Equal("WARNING", ImageRemedies.LevelOfLine("img comes from a registry and has Python libraries with a vulnerability moderate or worse."));
    }

    [Fact]
    public async Task Warn_says_it_and_builds_on_and_off_checks_nothing()
    {
        var (warned, _) = Make(ImageSecurityPolicy.Warn);
        var lines = new List<string>();
        await warned.GuardAsync(["app:1"], (level, text) => lines.Add($"{level} {text}"), CancellationToken.None);
        Assert.Contains(lines, line => line.Contains("built anyway", StringComparison.Ordinal));

        var (off, runner) = Make(ImageSecurityPolicy.Off);
        await off.GuardAsync(["app:1"], (_, _) => { }, CancellationToken.None);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task An_image_with_no_package_to_read_is_said_to_be_unchecked()
    {
        var store = Store(ImageSecurityPolicy.Block);
        var security = new ImageSecurity(Exporting(), new HttpClient(new Osv()), store, NullLogger<ImageSecurity>.Instance);
        var lines = new List<string>();

        await security.GuardAsync(["static:1"], (level, text) => lines.Add($"{level} {text}"), CancellationToken.None);

        Assert.Contains(lines, line => line.Contains("has no package to check", StringComparison.Ordinal) && line.Contains("not a clean image", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_libraries_are_read_from_the_files_never_by_running_the_image()
    {
        var (security, runner) = Make(ImageSecurityPolicy.Warn);

        await security.GuardAsync(["app:1"], (_, _) => { }, CancellationToken.None);

        // Made and exported, never started: no run, no start, no exec of the image.
        Assert.DoesNotContain(runner.Calls, call => call is ["container", "run" or "start" or "exec", ..]);
        Assert.Contains(runner.Calls, call => call is ["container", "export", ..]);
    }

    [Fact]
    public async Task Every_installed_library_is_read_once_from_any_site_packages()
    {
        var archive = Path.Combine(TestHost.TempDataDirectory(), "image.tar");
        WriteArchive(archive, [("flask", "3.0.2")], venv: [("flask", "3.0.2"), ("rich", "13.7.1")]);

        Assert.Equal([("flask", "3.0.2"), ("rich", "13.7.1")], Named(await ImageSecurity.InstalledAsync(archive, CancellationToken.None)));
    }

    [Fact]
    public async Task An_alpine_image_s_packages_are_read_by_their_origin_in_its_release()
    {
        var archive = Path.Combine(TestHost.TempDataDirectory(), "alpine.tar");
        WriteFiles(archive,
            ("etc/os-release", "NAME=\"Alpine Linux\"\nID=alpine\nVERSION_ID=3.18.4\n"),
            ("lib/apk/db/installed", "C:Q1\nP:libcrypto3\nV:3.1.0-r0\no:openssl\n\nP:busybox\nV:1.36.0-r0\no:busybox\n\nP:libssl3\nV:3.1.0-r0\no:openssl\n"));

        var installed = await ImageSecurity.InstalledAsync(archive, CancellationToken.None);

        // libcrypto3 and libssl3 are both openssl, as OSV.dev names them: once.
        Assert.Equal(["Alpine:v3.18 busybox 1.36.0-r0", "Alpine:v3.18 openssl 3.1.0-r0"], installed!.Select(p => $"{p.Ecosystem} {p.Name} {p.Version}"));
    }

    [Fact]
    public async Task A_debian_image_s_installed_packages_are_read_by_their_source()
    {
        var archive = Path.Combine(TestHost.TempDataDirectory(), "debian.tar");
        WriteFiles(archive,
            ("usr/lib/os-release", "ID=debian\nVERSION_ID=\"12\"\n"),
            ("var/lib/dpkg/status",
                "Package: libssl3\nStatus: install ok installed\nSource: openssl\nVersion: 3.0.9-1\n\n"
                + "Package: zlib1g\nStatus: install ok installed\nSource: zlib (1:1.2.13.dfsg-1)\nVersion: 1:1.2.13.dfsg-1+b1\n\n"
                + "Package: oldlib\nStatus: deinstall ok config-files\nVersion: 1.0\n"));

        var installed = await ImageSecurity.InstalledAsync(archive, CancellationToken.None);

        // By source, at the source's version when it gives one; a package removed but for its configuration is not installed.
        Assert.Equal(["Debian:12 openssl 3.0.9-1", "Debian:12 zlib 1:1.2.13.dfsg-1"], installed!.Select(p => $"{p.Ecosystem} {p.Name} {p.Version}"));
    }

    [Fact]
    public async Task A_python_library_debian_installed_is_its_package_s_not_pypi_s()
    {
        var archive = Path.Combine(TestHost.TempDataDirectory(), "debian-python.tar");
        WriteFiles(archive,
            ("usr/lib/python3/dist-packages/flask-3.1.1.dist-info/METADATA", "Metadata-Version: 2.1\nName: Flask\nVersion: 3.1.1\n"),
            ("usr/local/lib/python3.13/dist-packages/rich-13.7.1.dist-info/METADATA", "Metadata-Version: 2.1\nName: rich\nVersion: 13.7.1\n"));

        // python3-flask is Debian's, checked by its tracker as its package; what pip put in /usr/local is PyPI's.
        Assert.Equal([("rich", "13.7.1")], Named(await ImageSecurity.InstalledAsync(archive, CancellationToken.None)));
    }

    [Fact]
    public async Task A_fix_only_ubuntu_pro_carries_is_one_only_for_an_image_attached_to_it()
    {
        (string, string)[] noble = [("etc/os-release", "ID=ubuntu\nVERSION_ID=\"24.04\"\n"), ("var/lib/dpkg/status", "Package: libcjson1\nStatus: install ok installed\nSource: cjson\nVersion: 1.7.17-1\n\n")];
        async Task<string> ProOf(params (string, string)[] files)
        {
            var archive = Path.Combine(TestHost.TempDataDirectory(), "ubuntu.tar");
            WriteFiles(archive, [.. noble, .. files]);
            return Assert.Single((await ImageSecurity.InstalledAsync(archive, CancellationToken.None))!, p => p.Ecosystem == Installed.UbuntuPro).Name;
        }

        Assert.Equal(Installed.Free, await ProOf());
        // Detached as Canonical's Dockerfile does it, the sources are gone; left attached, they and their credentials stay.
        Assert.Equal(Installed.Free, await ProOf(("etc/apt/sources.list.d/ubuntu-esm-apps.sources", "Types: deb\n")));
        Assert.Equal(Installed.Attached, await ProOf(("etc/apt/sources.list.d/ubuntu-esm-apps.sources", "Types: deb\n"), ("etc/apt/auth.conf.d/90ubuntu-advantage", "machine esm.ubuntu.com\n")));

        ImageVulnerability[] cjson = [new("cjson", "1.7.17-1", "UBUNTU-CVE-1", "", "moderate", "", "", "Ubuntu:24.04", "1.7.17-1ubuntu0.1~esm3")];
        Assert.False(ImageSecurity.Mendable(ImageSecurity.Reachable([.. cjson], ubuntuPro: false)[0]));
        Assert.Equal("1.7.17-1ubuntu0.1~esm3", ImageSecurity.Reachable([.. cjson], ubuntuPro: true)[0].FixedIn);
        Assert.True(ImageSecurity.Mendable(ImageSecurity.Reachable([.. cjson], ubuntuPro: true)[0]));
        // A Python library with no fix can still be replaced or taken out.
        Assert.True(ImageSecurity.Mendable(new ImageVulnerability("ecdsa", "0.19.2", "GHSA-1", "", "high", "", "")));
    }

    [Fact]
    public void A_distribution_osv_dev_does_not_know_gives_no_ecosystem()
    {
        Assert.Equal("Ubuntu:22.04", ImageSecurity.Ecosystem(new Dictionary<string, string> { ["ID"] = "ubuntu", ["VERSION_ID"] = "22.04" }));
        Assert.Null(ImageSecurity.Ecosystem(new Dictionary<string, string> { ["ID"] = "kali", ["VERSION_ID"] = "2026.2" }));
        Assert.Null(ImageSecurity.Ecosystem(new Dictionary<string, string> { ["ID"] = "debian" }));
    }

    [Fact]
    public async Task A_library_uv_links_from_its_cache_is_read_through_the_link_and_the_cache_alone_is_not_installed()
    {
        var archive = Path.Combine(TestHost.TempDataDirectory(), "uv.tar");
        using (var file = File.Create(archive))
        using (var tar = new TarWriter(file))
        {
            const string cached = "root/.cache/uv/archive-v0/abc/pypdf-6.21.1.dist-info/METADATA";
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, cached)
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("Metadata-Version: 2.1\nName: pypdf\nVersion: 6.21.1\n")),
            });
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "root/.cache/uv/archive-v0/def/black-24.2.0.dist-info/METADATA")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("Metadata-Version: 2.1\nName: black\nVersion: 24.2.0\n")),
            });
            tar.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "usr/local/lib/python3.12/site-packages/pypdf-6.21.1.dist-info/METADATA") { LinkName = cached });
        }

        // pypdf is installed through its link; black is only in the cache.
        Assert.Equal([("pypdf", "6.21.1")], Named(await ImageSecurity.InstalledAsync(archive, CancellationToken.None)));
    }

    /// <summary>The names and versions read, for the tests of Python libraries.</summary>
    /// <summary>The Python libraries read, by name and version; what is read beside them (each one's environment) left out.</summary>
    private static List<(string, string)> Named(List<Installed>? installed) => [.. (installed ?? []).Where(p => p.Ecosystem == Installed.PyPI).Select(p => (p.Name, p.Version))];

    /// <summary>An exported filesystem holding these files and nothing else.</summary>
    private static void WriteFiles(string path, params (string Name, string Text)[] files)
    {
        using var file = File.Create(path);
        using var tar = new TarWriter(file);
        foreach (var (name, text) in files)
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
        }
    }

    /// <summary>wslc as the check asks it: a container of the image made, and its files exported as an archive holding these libraries' metadata.</summary>
    private static FakeWslcRunner Exporting(params (string Name, string Version)[] libraries) =>
        new FakeWslcRunner()
            .AnswerWhen(args => args is ["container", "create", ..], "")
            .AnswerWhen(args => args is ["container", "export", ..], args => WriteArchive(args[args.ToList().IndexOf("--output") + 1], libraries));

    /// <summary>An exported filesystem: the libraries in the image's own site-packages, and others in a virtual environment's.</summary>
    private static void WriteArchive(string path, (string Name, string Version)[] libraries, (string Name, string Version)[]? venv = null)
    {
        using var file = File.Create(path);
        using var tar = new TarWriter(file);
        void Write(string folder, (string Name, string Version) library) =>
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{folder}/{library.Name}-{library.Version}.dist-info/METADATA")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes(
                    $"Metadata-Version: 2.1\nName: {library.Name}\nVersion: {library.Version}\n\nVersion: 0.0 in the description is not read.\n")),
            });

        foreach (var library in libraries)
        {
            Write("usr/local/lib/python3.12/site-packages", library);
        }

        foreach (var library in venv ?? [])
        {
            Write("opt/venv/lib/python3.12/site-packages", library);
        }
    }

    private static (ImageSecurity Security, FakeWslcRunner Runner) Make(string policy)
    {
        var runner = Exporting(Libraries);
        return (new ImageSecurity(runner, new HttpClient(new Osv()), Store(policy), NullLogger<ImageSecurity>.Instance), runner);
    }

    private static ImageSecuritySettingsStore Store(string policy)
    {
        var store = new ImageSecuritySettingsStore(Options.Create(new WslcOptions { DataDirectory = TestHost.TempDataDirectory() }));
        store.Set(new ImageSecuritySettings(policy));
        return store;
    }

    /// <summary>OSV.dev as it answers: flask 3.0.2 has one moderate advisory, fixed in 3.0.3; requests has none.</summary>
    /// <summary>
    /// OSV.dev for flask 3.0.2: GHSA-test-0001, moderate, fixed in 3.0.3 unless
    /// <paramref name="fixPublished"/> is false; then only a commit fixes it, in a GIT
    /// range, as orjson's PYSEC-2026-4406, which is no version.
    /// </summary>
    private sealed class Osv(bool fixPublished = true) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri!.AbsolutePath switch
            {
                "/v1/querybatch" => """{"results": [{"vulns": [{"id": "GHSA-test-0001"}]}, {}]}""",
                "/v1/vulns/GHSA-test-0001" => """
                    {"id": "GHSA-test-0001", "aliases": ["CVE-2026-0001"], "database_specific": {"severity": "MODERATE"},
                     "affected": [{"package": {"name": "Flask", "ecosystem": "PyPI"},
                                   "ranges": [{"type": "GIT", "repo": "https://github.com/pallets/flask", "events": [{"introduced": "728c464f"}, {"fixed": "506b3fa4"}]},
                                              {"type": "ECOSYSTEM", "events": [{"introduced": "0"}FIXED]}]}]}
                    """.Replace("FIXED", fixPublished ? """, {"fixed": "3.0.3"}""" : "", StringComparison.Ordinal),
                _ => null,
            };
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
