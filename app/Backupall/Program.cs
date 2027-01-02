using System.Threading.RateLimiting;
using Backupall;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);
string Folder(string name, string fallback) => Path.GetFullPath(builder.Configuration[name] ?? fallback);
var options = new Options(Folder("BACKUPALL_DATA", "/data"), Folder("BACKUPALL_BACKUPS", "/backups"), Folder("BACKUPALL_WORK", "/work"), Folder("BACKUPALL_POSTGRES", "/usr/lib/postgresql"));

builder.Services.AddBackupall(options);
builder.Services.AddHostedService(s => s.GetRequiredService<Runner>());
builder.Services.AddHostedService(s => s.GetRequiredService<Scheduler>());
builder.Services.AddHostedService(s => s.GetRequiredService<Notifier>());
builder.Services.AddHostedService(s => s.GetRequiredService<Snapshots>());
builder.Services.AddDataProtection().SetApplicationName("backupall").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(options.DataFolder, "session-keys")));
builder.Services.AddAuthorization();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "backupall";
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.ExpireTimeSpan = TimeSpan.FromDays(14);
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("password", _ => RateLimitPartition.GetFixedWindowLimiter("all", _ => new() { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();
TemporaryPostgres.RemoveRest(options);
// For a forgotten password: whoever can write to the folder of the data may choose a new one.
var reset = Path.Combine(options.DataFolder, "reset-password");
if (File.Exists(reset))
{
    app.Services.GetRequiredService<Database>().RemoveSetting("password");
    File.Delete(reset);
}
var store = app.Services.GetRequiredService<StoreState>();
await store.Update();
if (store.Error is null) await app.Services.GetRequiredService<Catalog>().Load(removeRest: true);
else app.Logger.LogError("The folder of the backups cannot be used: {Error}", store.Error);

app.Use(async (http, next) =>
{
    try { await next(http); }
    catch (UserError e) when (!http.Response.HasStarted)
    {
        http.Response.StatusCode = 400;
        await http.Response.WriteAsJsonAsync(new { error = e.Message });
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
Api.Map(app);
BucketApi.Map(app);
NotificationApi.Map(app);
Reports.Map(app);
app.MapFallbackToFile("index.html");
app.Run();

public static class Setup
{
    public static IServiceCollection AddBackupall(this IServiceCollection services, Options options) => services
        .AddSingleton(options)
        .AddSingleton<IBackupStore>(new FolderStore(options.BackupFolder))
        .AddSingleton<Database>().AddSingleton<Secrets>().AddSingleton<Catalog>().AddSingleton<StoreState>().AddSingleton<PgTools>()
        .AddSingleton<BackupJob>().AddSingleton<RestoreJob>().AddSingleton<BucketJob>().AddSingleton<BucketRestoreJob>().AddSingleton<Inventory>().AddSingleton<Runner>().AddSingleton<Scheduler>()
        .AddSingleton<NotificationStore>().AddSingleton<NotificationSender>().AddSingleton<Notifier>()
        .AddSingleton<Snapshots>().AddSingleton<Reports>();
}
