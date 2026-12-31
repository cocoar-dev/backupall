using MimeKit;

namespace Backupall;

/// <param name="Secret">Empty keeps the one there is.</param>
public sealed record ChannelInput(string Kind, string Name, ChannelSettings Settings, string? Secret, string[] Events, Times? Summary, bool Paused);

public static class NotificationApi
{
    private static Message Test => new("test", "Test von backupall", "Meldungen kommen hier an.", DateTimeOffset.UtcNow);

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api/notifications").RequireAuthorization();
        api.MapGet("", (NotificationStore store) =>
        {
            var channels = store.Channels();
            var names = channels.ToDictionary(c => c.Id, c => c.Name);
            return new
            {
                channels = channels.Select(c => Describe(c, store)),
                recent = store.Recent(30).Where(m => names.ContainsKey(m.ChannelId))
                    .Select(m => new { m.Id, channel = names[m.ChannelId], m.Message.Kind, m.Message.Title, m.Message.Text, m.Message.At, m.State, m.Error }),
            };
        });
        api.MapPost("/channels", (ChannelInput input, NotificationStore store, Secrets secrets) =>
        {
            var channel = From(input, null, secrets);
            CheckName(channel, store);
            return new { id = store.Add(channel) };
        });
        api.MapPut("/channels/{id:long}", (long id, ChannelInput input, NotificationStore store, Secrets secrets) =>
        {
            var channel = From(input, store.Channel(id), secrets);
            CheckName(channel, store);
            store.Update(channel);
        });
        api.MapDelete("/channels/{id:long}", (long id, NotificationStore store) => store.Delete(id));
        // For what the dialog holds, before it is saved.
        api.MapPost("/test", (ChannelInput input, long? id, NotificationStore store, NotificationSender sender, Secrets secrets, CancellationToken ct) =>
            Try(sender, From(input, id is { } known ? store.Channel(known) : null, secrets), ct));
        api.MapPost("/channels/{id:long}/test", async (long id, NotificationStore store, NotificationSender sender, CancellationToken ct) =>
        {
            try { await Try(sender, store.Channel(id), ct); }
            catch (UserError e) { store.SetResult(id, e.Message, DateTimeOffset.UtcNow); throw; }
            store.SetResult(id, null, DateTimeOffset.UtcNow);
        });
        api.MapPost("/services", (ChannelInput input, long? id, NotificationStore store, NotificationSender sender, Secrets secrets, CancellationToken ct) =>
            sender.Services(From(input with { Settings = input.Settings with { Service = "notify" } }, id is { } known ? store.Channel(known) : null, secrets), ct));
    }

    private static async Task Try(NotificationSender sender, Channel channel, CancellationToken ct)
    {
        if (await sender.Send(channel, Test, ct) is { } missing) throw new UserError(missing);
    }

    private static object Describe(Channel c, NotificationStore store) => new
    {
        c.Id, c.Kind, c.Name, c.Settings, hasSecret = c.Secret is not null, c.Events, c.Summary, c.Paused, c.LastOkAt,
        lastError = c.LastErrorAt > (c.LastOkAt ?? DateTimeOffset.MinValue) ? c.LastError : null, c.LastErrorAt, waiting = store.Pending(c.Id).Count,
    };

    private static void CheckName(Channel channel, NotificationStore store)
    {
        if (channel.Name.Length == 0) throw new UserError("Der Name fehlt.");
        if (store.Channels().Any(c => c.Id != channel.Id && c.Name == channel.Name)) throw new UserError("Einen Kanal mit diesem Namen gibt es schon.");
    }

    private static Channel From(ChannelInput input, Channel? known, Secrets secrets)
    {
        var kind = known?.Kind ?? input.Kind;
        var secret = input.Secret?.Trim() is { Length: > 0 } given ? given : null;
        var s = input.Settings;
        ChannelSettings settings;
        switch (kind)
        {
            case "homeassistant":
                if (secret is null && known?.Secret is null) throw new UserError("Der Token fehlt.");
                if (string.IsNullOrWhiteSpace(s.Service)) throw new UserError("Bitte einen Dienst auswählen.");
                var service = s.Service.Trim();
                settings = new(Url: Address(s.Url).AbsoluteUri.TrimEnd('/'), Service: service.StartsWith("notify.", StringComparison.Ordinal) ? service["notify.".Length..] : service);
                break;
            case "mail":
                if (string.IsNullOrWhiteSpace(s.Host)) throw new UserError("Der Mailserver fehlt.");
                if (s.Port is < 1 or > 65535) throw new UserError("Der Port muss zwischen 1 und 65535 liegen.");
                if (s.Tls is not ("starttls" or "tls" or "none")) throw new UserError("Unbekannte Verschlüsselung.");
                var user = string.IsNullOrWhiteSpace(s.User) ? null : s.User.Trim();
                if (user is not null && secret is null && known?.Secret is null) throw new UserError("Das Passwort fehlt.");
                settings = new(Host: s.Host.Trim(), Port: s.Port, Tls: s.Tls, User: user, From: Mails(s.From, "Der Absender", 1), To: Mails(s.To, "Der Empfänger", 50));
                break;
            case "webhook":
                if (secret is null && known?.Secret is null) throw new UserError("Die Adresse fehlt.");
                // The whole address often is the key to the service behind it, so only its host is shown.
                settings = secret is null ? known!.Settings : new(Host: Address(secret).Authority);
                break;
            default: throw new UserError("Unbekannte Art von Kanal.");
        }
        if (input.Events.FirstOrDefault(e => !Notifier.Events.Contains(e)) is not null) throw new UserError("Unbekanntes Ereignis.");
        if (input.Summary is { Kind: not ("daily" or "weekly") }) throw new UserError("Eine Zusammenfassung gibt es täglich oder wöchentlich.");
        input.Summary?.Check();
        var now = DateTimeOffset.UtcNow;
        var sameSummary = known is { Paused: false, Summary: not null } && System.Text.Json.JsonSerializer.Serialize(known.Summary, Json.Web) == System.Text.Json.JsonSerializer.Serialize(input.Summary, Json.Web);
        return new(known?.Id ?? 0, kind, input.Name.Trim(), settings, secret is null ? known?.Secret : secrets.Protect(secret), input.Events.Distinct().ToArray(), input.Summary, input.Paused,
            known is { Paused: false } ? known.Since : now, sameSummary ? known!.SummaryCheckedAt : now);
    }

    private static Uri Address(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0
            ? uri : throw new UserError("Die Adresse muss mit http:// oder https:// beginnen und darf kein Passwort enthalten.");

    private static string Mails(string? text, string what, int most)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new UserError($"{what} fehlt.");
        if (!InternetAddressList.TryParse(text, out var list) || list.Count == 0 || list.Any(a => a is not MailboxAddress m || !m.Address.Contains('@'))) throw new UserError($"{what} ist keine gültige Mailadresse.");
        return list.Count <= most ? text.Trim() : throw new UserError($"{what}: höchstens {most}.");
    }
}
