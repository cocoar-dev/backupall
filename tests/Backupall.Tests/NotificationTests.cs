using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Backupall.Tests;

public sealed class NotificationTests
{
    private const string Away = "Der Server 192.0.2.10:5432 ist nicht erreichbar: Connection timed out";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static DateTimeOffset In(double minutes) => DateTimeOffset.UtcNow.AddMinutes(minutes);
    private static Task Tick(World world, DateTimeOffset at) => world.Get<Notifier>().Tick(at, Ct);

    private static Server AddServer(World world, string name, params string[] databases)
    {
        var id = world.Db.AddServer(new(0, name.ToLowerInvariant(), name, "192.0.2.10", 5432, "postgres", world.Get<Secrets>().Protect("egal"), 1, null, null));
        world.Db.SetDatabases(id, databases.Select(d => (d, 1L)).ToList());
        return world.Db.Server(id);
    }

    private static void Secure(World world, Server server, Times? times = null)
    {
        var schedule = world.Db.AddSchedule(new(0, "Plan " + server.Name, times ?? new("daily", At: ["03:30"]), new(1, 0, 0, 0), false, DateTimeOffset.UtcNow));
        world.Db.SetRules(server.Id, [("*", schedule, false)]);
    }

    private static void End(World world, Server server, string database, string? error, string kind = "backup", string? status = null) =>
        world.Db.EndRun(world.Db.AddRun(kind, server, database, "schedule", null, null), status ?? (error is null ? "ok" : "failed"), error, 0, null);

    private static Task AddBackup(World world, Server server, string database, DateTimeOffset at) => world.Catalog.Add(new()
    {
        Id = world.Catalog.NewId(server.Key, database, at), ServerKey = server.Key, ServerName = server.Name, Database = database, CreatedAt = at, Trigger = "schedule", ToolMajor = 18, Seconds = 1, RolePasswords = true, Files = [],
        Facts = new() { ServerVersion = "18", ServerMajor = 18, Superuser = "postgres", Owner = "postgres", Encoding = "UTF8", LocaleProvider = "c", Collate = "C", Ctype = "C", Size = 1, Tables = 1, Extensions = [], Roles = [], Settings = [] },
    });

    private static long AddWebhook(World world, WebServer web, string[]? events = null, string name = "Webhook", Times? summary = null) =>
        world.Get<NotificationStore>().Add(new(0, "webhook", name, new(Host: "127.0.0.1"), world.Get<Secrets>().Protect(web.Url + "/hook/geheim"), events ?? Notifier.Events, summary, false, In(-1), In(-1)));

    [Fact]
    public async Task Forty_failures_of_a_server_that_is_away_are_one_message_and_the_next_ones_are_none()
    {
        await using var world = new World();
        await using var web = await WebServer.Start();
        var names = Enumerable.Range(1, 40).Select(i => $"db{i:00}").ToArray();
        var server = AddServer(world, "Prod", [.. names, "spaeter"]);
        Secure(world, server);
        AddWebhook(world, web);

        foreach (var name in names[..20]) End(world, server, name, Away);
        var open = world.Db.AddRun("backup", server, names[20], "schedule", null, null);
        await Tick(world, In(2));
        Assert.Empty(web.Received);
        world.Db.EndRun(open, "failed", Away, 0, null);
        foreach (var name in names[21..]) End(world, server, name, Away.Replace("timed out", "refused"));
        await Tick(world, In(0.5));
        Assert.Empty(web.Received);
        await Tick(world, In(2));

        var message = Assert.Single(web.Received).Body;
        Assert.Equal("problem", message.GetProperty("kind").GetString());
        Assert.Equal("Prod nicht erreichbar", message.GetProperty("title").GetString());
        Assert.StartsWith("Prod: 40 Backups fehlgeschlagen\ndb01, db02,", message.GetProperty("text").GetString());
        Assert.Contains(Away, message.GetProperty("text").GetString());

        // Another schedule meets the same server, and the app starts anew in between.
        await world.Restart();
        End(world, server, "spaeter", Away);
        foreach (var name in names) End(world, server, name, Away);
        await Tick(world, In(120));
        Assert.Single(web.Received);

        End(world, server, names[0], Away);
        await Tick(world, In(24.5 * 60));
        Assert.Equal(2, web.Received.Count);
        await Tick(world, In(24.6 * 60));
        Assert.Equal(2, web.Received.Count);
        await Tick(world, In(50 * 60));
        Assert.Equal(3, web.Received.Count);
        Assert.StartsWith("Weiterhin: ", web.Received.Last().Body.GetProperty("title").GetString());
    }

    [Fact]
    public async Task What_works_again_is_said_once_and_a_new_failure_counts_anew()
    {
        await using var world = new World();
        await using var web = await WebServer.Start();
        var server = AddServer(world, "Prod", "shelf", "wiki", "alt");
        Secure(world, server);
        AddWebhook(world, web);
        string Last() => web.Received.Last().Body.GetProperty("title").GetString()!;

        foreach (var name in new[] { "shelf", "wiki", "alt" }) End(world, server, name, "pg_dump: permission denied");
        await Tick(world, DateTimeOffset.UtcNow.AddMinutes(1.01));
        Assert.Equal("3 Backups fehlgeschlagen auf Prod", Last());

        // What was told lies a minute in the future of the runs that follow.
        await world.Restart();
        SetToldBack(world);
        End(world, server, "shelf", null);
        End(world, server, "wiki", null);
        End(world, server, "shelf", null, status: "cancelled");
        // A database that is not there any more did not recover.
        world.Db.SetDatabases(server.Id, [("shelf", 1), ("wiki", 1)]);
        await Tick(world, In(2));
        Assert.Equal((2, "Läuft wieder: 2 Backups auf Prod"), (web.Received.Count, Last()));
        await Tick(world, In(3));
        Assert.Equal(2, web.Received.Count);

        End(world, server, "shelf", "pg_dump: permission denied");
        await Tick(world, In(2));
        Assert.Equal((3, "Backup fehlgeschlagen: shelf auf Prod"), (web.Received.Count, Last()));
    }

    private static void SetToldBack(World world) => SetTimes(world, "update notify_told set at = $0", In(-1));

    private static void SetTimes(World world, string sql, DateTimeOffset at)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(world.Options.DataFolder, "backupall.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$0", at.UtcDateTime.ToString("O"));
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task A_server_that_was_back_in_between_is_reported_again()
    {
        await using var world = new World();
        await using var web = await WebServer.Start();
        var server = AddServer(world, "Prod", "a", "b");
        Secure(world, server);
        AddWebhook(world, web, ["failed"]);
        End(world, server, "a", Away);
        await Tick(world, In(2));
        SetToldBack(world);
        End(world, server, "a", null);
        End(world, server, "b", Away);
        await Tick(world, In(2));
        Assert.Equal(2, web.Received.Count);
    }

    [Fact]
    public async Task A_run_that_somebody_cancelled_is_no_failure_and_a_channel_hears_only_what_it_asked_for()
    {
        await using var world = new World();
        await using var web = await WebServer.Start();
        var server = AddServer(world, "Prod", "shelf");
        End(world, server, "shelf", "von früher", kind: "restore");
        SetTimes(world, "update run set finished_at = $0", In(-10));
        AddWebhook(world, web, ["failed"]);
        End(world, server, "shelf", null, status: "cancelled");
        End(world, server, "kopie", null, kind: "restore");
        await Tick(world, In(2));
        Assert.Empty(web.Received);

        AddWebhook(world, web, ["restored"], "Zweiter");
        End(world, server, "shelf", "Die Prüfsumme stimmt nicht.", kind: "probe");
        await Tick(world, In(2));
        Assert.Equal(["Probe-Restore fehlgeschlagen: shelf auf Prod", "Restore fertig: kopie auf Prod"], web.Received.Select(r => r.Body.GetProperty("title").GetString()!).Order());
        await Tick(world, In(26 * 60));
        Assert.Equal(2, web.Received.Count);
    }

    [Fact]
    public async Task A_backup_that_does_not_come_is_overdue_after_the_grace_period()
    {
        await using var world = new World();
        await using var web = await WebServer.Start();
        await world.Get<StoreState>().Update();
        var server = AddServer(world, "Prod", "shelf", "neu", "frei");
        Secure(world, server, new("hourly", 1, ["00:00"]));
        world.Db.SetChoices([new(server.Id, "frei", "exclude", null, false)]);
        AddWebhook(world, web);
        await AddBackup(world, server, "shelf", In(-60 * 24 * 5));

        // The old backup counts only from when the schedule applies.
        await Tick(world, In(0));
        await Tick(world, In(170));
        Assert.Empty(web.Received);
        await Tick(world, In(60 + 181));
        await Tick(world, In(60 + 185));
        var body = Assert.Single(web.Received).Body;
        Assert.Equal("2 Backups überfällig auf Prod", body.GetProperty("title").GetString());
        Assert.Contains("Es gibt noch kein Backup.", body.GetProperty("text").GetString());
        Assert.DoesNotContain("frei", body.GetProperty("text").GetString());

        // A failure says more than that it is late.
        await AddBackup(world, server, "neu", In(60 + 186));
        End(world, server, "shelf", "Die Platte ist voll.");
        await Tick(world, In(60 + 190));
        Assert.Equal(["Backup fehlgeschlagen: shelf auf Prod", "Läuft wieder: Backup von neu auf Prod"], web.Received.Skip(1).Select(r => r.Body.GetProperty("title").GetString()!).Order());
    }

    [Fact]
    public async Task The_folder_of_the_backups_that_is_gone_is_reported_and_so_is_its_return()
    {
        await using var world = new World();
        await using var web = await WebServer.Start();
        await world.Get<StoreState>().Update();
        var server = AddServer(world, "Prod", "shelf");
        Secure(world, server);
        AddWebhook(world, web);
        var moved = world.Options.BackupFolder + "-weg";
        Directory.Move(world.Options.BackupFolder, moved);
        await world.Get<StoreState>().Update();
        End(world, server, "shelf", world.Get<StoreState>().Error);
        await Tick(world, In(0));
        await Tick(world, In(2));
        Assert.Equal("Backup-Ordner nicht nutzbar", Assert.Single(web.Received).Body.GetProperty("title").GetString());

        Directory.Move(moved, world.Options.BackupFolder);
        await world.Get<StoreState>().Update();
        await Tick(world, In(3));
        Assert.Equal("Backup-Ordner wieder nutzbar", web.Received.Last().Body.GetProperty("title").GetString());
    }

    [Fact]
    public async Task What_cannot_be_sent_is_tried_again_in_order_and_given_up_after_half_a_day()
    {
        await using var world = new World();
        await using var web = await WebServer.Start();
        web.Status = 500;
        var server = AddServer(world, "Prod", "shelf");
        Secure(world, server);
        var channel = AddWebhook(world, web);
        var store = world.Get<NotificationStore>();
        End(world, server, "shelf", "kaputt");
        await Tick(world, In(2));
        Assert.Equal("127.0.0.1 antwortet mit dem Fehler 500.", store.Channel(channel).LastError);
        await Tick(world, In(2.5));
        Assert.Single(web.Received);

        End(world, server, "kopie", null, kind: "restore");
        await Tick(world, In(3.5));
        Assert.Equal((2, 2), (web.Received.Count, store.Pending(channel).Count));
        web.Status = 200;
        await world.Restart();
        await Tick(world, In(20));
        store = world.Get<NotificationStore>();
        Assert.Equal(["Backup fehlgeschlagen: shelf auf Prod", "Restore fertig: kopie auf Prod"], web.Received.Skip(2).Select(r => r.Body.GetProperty("title").GetString()));
        Assert.NotNull(store.Channel(channel).LastOkAt);

        web.Status = 500;
        End(world, server, "kopie", null, kind: "restore");
        await Tick(world, In(22));
        await Tick(world, In(22 + 12 * 60));
        Assert.Empty(store.Pending(channel));
        Assert.Equal("failed", store.Recent(1)[0].State);
    }

    [Fact]
    public async Task The_summary_comes_at_its_time_and_names_what_is_open()
    {
        await using var world = new World();
        await using var web = await WebServer.Start();
        var server = AddServer(world, "Prod", "shelf", "wiki");
        Secure(world, server, new("cron", Cron: "30 3 29 2 *"));
        AddWebhook(world, web, [], summary: new("daily", At: ["08:00"]));
        End(world, server, "shelf", null);
        End(world, server, "wiki", "kaputt");
        await Tick(world, In(0));
        Assert.Empty(web.Received);
        await Tick(world, In(24 * 60));
        await Tick(world, In(24 * 60 + 1));
        var body = Assert.Single(web.Received).Body;
        Assert.Equal("Zusammenfassung: 1 Problem offen", body.GetProperty("title").GetString());
        Assert.Contains("Backups: 1 gelungen, 1 fehlgeschlagen", body.GetProperty("text").GetString());
        Assert.Contains("wiki", body.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Home_Assistant_gets_its_token_and_names_its_services()
    {
        await using var world = new World();
        await using var web = await WebServer.Start();
        web.Answer = """[{"domain":"light","services":{"turn_on":{}}},{"domain":"notify","services":{"send_message":{},"persistent_notification":{},"mobile_app_handy":{}}}]""";
        var sender = world.Get<NotificationSender>();
        var channel = new Channel(1, "homeassistant", "HA", new(Url: web.Url + "/", Service: "mobile_app_handy"), world.Get<Secrets>().Protect("token-1"), [], null, false, In(0), In(0));
        Assert.Equal(["mobile_app_handy", "persistent_notification"], await sender.Services(channel, Ct));
        await sender.Send(channel, new("test", "Titel", new('x', 5000), In(0)), Ct);
        var sent = web.Received.Last();
        Assert.Equal(("/api/services/notify/mobile_app_handy", "Bearer token-1"), (sent.Path, sent.Authorization));
        Assert.Equal("Titel", sent.Body.GetProperty("title").GetString());
        Assert.InRange(sent.Body.GetProperty("message").GetString()!.Length, 1000, 1600);

        foreach (var (status, text) in new[] { (401, "lehnt den Token ab"), (400, "notify.mobile_app_handy"), (302, "leitet auf eine andere Adresse weiter") })
        {
            web.Status = status;
            Assert.Contains(text, (await Assert.ThrowsAsync<UserError>(() => sender.Send(channel, new("test", "T", "x", In(0)), Ct))).Message);
        }
    }

    [Fact]
    public async Task A_mail_reaches_its_recipients()
    {
        await using var world = new World();
        using var smtp = new SmtpServer();
        var sender = world.Get<NotificationSender>();
        var channel = new Channel(1, "mail", "Mail", new(Host: "127.0.0.1", Port: smtp.Port, Tls: "none", User: "app", From: "backupall <app@example.org>", To: "a@example.org, b@example.org"),
            world.Get<Secrets>().Protect("geheim"), [], null, false, In(0), In(0));
        var message = new Message("problem", "Backup überfällig: shelf", "Zeile eins\nZeile zwei", In(0));
        Assert.Null(await sender.Send(channel, message, Ct));
        Assert.Contains("RCPT TO:<b@example.org>", smtp.Lines);
        Assert.Contains("Zeile zwei", smtp.Lines);
        Assert.Contains(smtp.Lines, l => l.StartsWith("Subject: ") && l.Contains("=?"));

        // The others get it all the same.
        smtp.Refuses = "b@example.org";
        Assert.Contains("b@example.org", await sender.Send(channel, message, Ct));
        smtp.Refuses = "app";
        Assert.Equal("127.0.0.1 lehnt Benutzer oder Passwort ab.", (await Assert.ThrowsAsync<UserError>(() => sender.Send(channel, message, Ct))).Message);
    }

    [Fact]
    public async Task The_api_gives_no_secret_away_and_nobody_anything_without_signing_in()
    {
        await using var world = new World();
        await using var web = await WebServer.Start();
        await using var app = await App.Start(world);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Http.GetAsync("/api/notifications", Ct)).StatusCode);
        (await app.Http.PostAsJsonAsync("/api/setup", new { password = "ein langes passwort" }, Ct)).EnsureSuccessStatusCode();

        object Input(string kind, object settings, string? secret, bool paused = false, string? name = null) => new { kind, name = name ?? kind, settings, secret, events = new[] { "failed" }, summary = (object?)null, paused };
        async Task<long> Add(object input)
        {
            var response = await app.Http.PostAsJsonAsync("/api/notifications/channels", input, Ct);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetInt64();
        }
        var home = await Add(Input("homeassistant", new { url = web.Url, service = "notify.persistent_notification" }, "GEHEIM-token"));
        await Add(Input("mail", new { host = "192.0.2.25", port = 587, tls = "starttls", user = "app", from = "app@example.org", to = "a@example.org" }, "GEHEIM-passwort"));
        var hook = await Add(Input("webhook", new { }, web.Url + "/GEHEIM-pfad"));

        // Without a new secret the old one stays.
        (await app.Http.PutAsJsonAsync($"/api/notifications/channels/{home}", Input("homeassistant", new { url = web.Url, service = "persistent_notification" }, null, name: "Haus"), Ct)).EnsureSuccessStatusCode();
        (await app.Http.PutAsJsonAsync($"/api/notifications/channels/{hook}", Input("webhook", new { }, null), Ct)).EnsureSuccessStatusCode();
        foreach (var id in new[] { home, hook }) (await app.Http.PostAsync($"/api/notifications/channels/{id}/test", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["/api/services/notify/persistent_notification", "/GEHEIM-pfad"], web.Received.Select(r => r.Path));
        Assert.Equal("Bearer GEHEIM-token", web.Received.First().Authorization);

        web.Status = 500;
        var refused = await (await app.Http.PostAsync($"/api/notifications/channels/{hook}/test", null, Ct)).Content.ReadAsStringAsync(Ct);
        var all = await app.Http.GetStringAsync("/api/notifications", Ct);
        Assert.Contains("Fehler 500", all);
        Assert.Contains("Haus", all);
        Assert.DoesNotContain("GEHEIM", all + refused);
        Assert.Contains("GEHEIM-token", world.Get<Secrets>().Unprotect(world.Get<NotificationStore>().Channel(home).Secret!));

        foreach (var wrong in new[] { Input("webhook", new { }, "file:///etc/passwd", name: "x"), Input("homeassistant", new { url = web.Url }, "t", name: "x"), Input("mail", new { host = "h", from = "a@example.org", to = "keine" }, null, name: "x") })
            Assert.Equal(HttpStatusCode.BadRequest, (await app.Http.PostAsJsonAsync("/api/notifications/channels", wrong, Ct)).StatusCode);
        (await app.Http.DeleteAsync($"/api/notifications/channels/{home}", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(2, world.Get<NotificationStore>().Channels().Count);
    }

    /// <summary>Remembers what it was sent.</summary>
    private sealed class WebServer(WebApplication app) : IAsyncDisposable
    {
        public sealed record Request(string Path, string? Authorization, JsonElement Body);

        public ConcurrentQueue<Request> Received { get; } = new();
        public int Status { get; set; } = 200;
        public string Answer { get; set; } = "[]";
        public string Url => app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        public static async Task<WebServer> Start()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var server = new WebServer(app);
            app.Run(async http =>
            {
                if (http.Request.Method == "POST") server.Received.Enqueue(new(http.Request.Path, http.Request.Headers.Authorization, await JsonSerializer.DeserializeAsync<JsonElement>(http.Request.Body)));
                http.Response.StatusCode = server.Status;
                if (server.Status == 302) http.Response.Headers.Location = "/anders";
                await http.Response.WriteAsync(server.Answer);
            });
            await app.StartAsync(Ct);
            return server;
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    /// <summary>Speaks as much SMTP as one mail needs.</summary>
    private sealed class SmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public SmtpServer()
        {
            _listener.Start();
            _ = Task.Run(async () => { while (true) await Serve(await _listener.AcceptTcpClientAsync()); });
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public ConcurrentQueue<string> Lines { get; } = new();
        /// <summary>A recipient, or the user.</summary>
        public string? Refuses { get; set; }

        private async Task Serve(TcpClient client)
        {
            using var _ = client;
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            await using var writer = new StreamWriter(client.GetStream()) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 test");
            var data = false;
            while (await reader.ReadLineAsync() is { } line)
            {
                Lines.Enqueue(line);
                if (data && line != ".") continue;
                var refused = Refuses is { } r && (line.Contains(r) || (line.StartsWith("AUTH") && Encoding.UTF8.GetString(Convert.FromBase64String(line.Split(' ').Last())).Contains(r + "\0")));
                await writer.WriteLineAsync(line switch
                {
                    "." => "250 ok",
                    "DATA" => "354 go",
                    _ when line.StartsWith("EHLO") => "250-test\r\n250 AUTH PLAIN",
                    _ when line.StartsWith("AUTH") => refused ? "535 no" : "235 ok",
                    "QUIT" => "221 bye",
                    _ => refused ? "550 unknown" : "250 ok",
                });
                data = line == "DATA";
            }
        }

        public void Dispose() => _listener.Stop();
    }

    /// <summary>The whole app as a process of its own, on the folders of the world.</summary>
    private sealed class App(Process process, HttpClient http) : IAsyncDisposable
    {
        public HttpClient Http => http;

        public static async Task<App> Start(World world)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "Backupall.dll")]) { WorkingDirectory = world.Root };
            foreach (var (name, value) in new[] { ("BACKUPALL_DATA", world.Options.DataFolder), ("BACKUPALL_BACKUPS", world.Options.BackupFolder), ("BACKUPALL_WORK", world.Options.WorkFolder), ("ASPNETCORE_URLS", $"http://127.0.0.1:{port}"), ("ASPNETCORE_HTTP_PORTS", ""), ("Logging__LogLevel__Default", "Warning"), ("Logging__LogLevel__Microsoft.AspNetCore", "Warning") })
                start.Environment[name] = value;
            // What only one of them may create exists before the other one starts.
            world.Get<Secrets>();
            var app = new App(Process.Start(start)!, new HttpClient(new HttpClientHandler()) { BaseAddress = new($"http://127.0.0.1:{port}") });
            for (var i = 0; ; i++)
            {
                try { await app.Http.GetStringAsync("/health", Ct); return app; }
                catch (HttpRequestException) when (i < 150) { await Task.Delay(100, Ct); }
            }
        }

        public async ValueTask DisposeAsync()
        {
            http.Dispose();
            process.Kill();
            await process.WaitForExitAsync();
            process.Dispose();
        }
    }
}
