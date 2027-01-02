using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Backupall;

/// <summary>Brings one message to one channel. Every failure is a <see cref="UserError"/> without anything secret in it.</summary>
public sealed class NotificationSender(Secrets secrets) : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    // A redirect would turn the POST into a GET that succeeds and reports nothing.
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) }) { Timeout = Patience };

    public void Dispose() => _http.Dispose();

    /// <returns>Which part of it did not arrive, or null. Sending again would not help then.</returns>
    public async Task<string?> Send(Channel channel, Message message, CancellationToken ct)
    {
        switch (channel.Kind)
        {
            case "homeassistant": await HomeAssistant(channel, message, ct); return null;
            case "mail": return await Mail(channel, message, ct);
            default: await Webhook(channel, message, ct); return null;
        }
    }

    /// <summary>The services of Home Assistant that take a title and a text.</summary>
    public async Task<IReadOnlyList<string>> Services(Channel channel, CancellationToken ct)
    {
        using var response = await Ask(channel, HttpMethod.Get, "services", null, ct);
        try
        {
            using var all = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            // send_message goes to an entity and not to a service of its own.
            return all.RootElement.EnumerateArray().Where(d => d.GetProperty("domain").GetString() == "notify")
                .SelectMany(d => d.GetProperty("services").EnumerateObject().Select(s => s.Name)).Where(s => s != "send_message").Order().ToList();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException) { throw new UserError("Unter dieser Adresse antwortet kein Home Assistant.", e); }
    }

    private async Task HomeAssistant(Channel channel, Message message, CancellationToken ct)
    {
        // The services for phones refuse long messages.
        var text = message.Text.Length <= 1500 ? message.Text : message.Text[..1500] + " …";
        using var response = await Ask(channel, HttpMethod.Post, $"services/notify/{Uri.EscapeDataString(channel.Settings.Service!)}", new { title = message.Title, message = text }, ct);
    }

    private async Task<HttpResponseMessage> Ask(Channel channel, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, $"{channel.Settings.Url!.TrimEnd('/')}/api/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", SecretOf(channel));
        if (body is not null) request.Content = JsonContent.Create(body, options: Json.Web);
        var response = await Http(request, "Home Assistant", ct);
        if (response.IsSuccessStatusCode) return response;
        using (response)
            throw new UserError(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Home Assistant lehnt den Token ab.",
                HttpStatusCode.BadRequest when channel.Settings.Service is { } service => $"Home Assistant kennt „notify.{service}“ nicht oder lehnt die Nachricht ab.",
                HttpStatusCode.NotFound => "Unter dieser Adresse antwortet kein Home Assistant.",
                var status => Refused("Home Assistant", status),
            });
    }

    private async Task Webhook(Channel channel, Message message, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, SecretOf(channel));
        request.Content = JsonContent.Create(new { app = "backupall", kind = message.Kind, title = message.Title, text = message.Text, at = message.At }, options: Json.Web);
        using var response = await Http(request, request.RequestUri!.Host, ct);
        if (!response.IsSuccessStatusCode) throw new UserError(Refused(request.RequestUri!.Host, response.StatusCode));
    }

    private static string Refused(string who, HttpStatusCode status) => (int)status is >= 300 and < 400
        ? $"{who} leitet auf eine andere Adresse weiter. Bitte die endgültige eintragen, zum Beispiel mit https."
        : $"{who} antwortet mit dem Fehler {(int)status}.";

    private async Task<HttpResponseMessage> Http(HttpRequestMessage request, string who, CancellationToken ct)
    {
        try { return await _http.SendAsync(request, ct); }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new UserError($"{who} antwortet nicht.", e); }
        catch (HttpRequestException e) { throw new UserError($"{who} ist nicht erreichbar: {(e.InnerException ?? e).Message}", e); }
    }

    private async Task<string?> Mail(Channel channel, Message message, CancellationToken ct)
    {
        var s = channel.Settings;
        var mail = new MimeMessage { Subject = message.Title, Date = message.At, Body = new TextPart("plain") { Text = message.Text } };
        mail.From.AddRange(InternetAddressList.Parse(s.From!));
        mail.To.AddRange(InternetAddressList.Parse(s.To!));
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(Patience);
        try
        {
            using var client = new SmtpClient { CheckCertificateRevocation = false };
            await client.ConnectAsync(s.Host!, s.Port, s.Tls switch { "tls" => SecureSocketOptions.SslOnConnect, "none" => SecureSocketOptions.None, _ => SecureSocketOptions.StartTls }, patience.Token);
            if (!string.IsNullOrEmpty(s.User)) await client.AuthenticateAsync(s.User, SecretOf(channel), patience.Token);
            var result = await client.SendAsync(new PatientRequest(mail), patience.Token);
            // The mail is delivered. How the connection ends does not matter any more.
            try { await client.DisconnectAsync(true, patience.Token); }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { /* See above. */ }
            return result.RejectedRecipients.Count == 0 ? null : $"{s.Host} lehnt Empfänger ab: {string.Join(", ", result.RejectedRecipients)}. Die anderen haben die Mail bekommen.";
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new UserError($"{s.Host} antwortet nicht.", e); }
        catch (Exception e) when (e is not (OperationCanceledException or UserError))
        {
            throw new UserError(e switch
            {
                AuthenticationException => $"{s.Host} lehnt Benutzer oder Passwort ab.",
                SslHandshakeException => $"Mit {s.Host} kommt keine verschlüsselte Verbindung zustande. Bitte Port, Verschlüsselung und Zertifikat prüfen.",
                NotSupportedException => $"{s.Host} bietet die gewählte Verschlüsselung oder Anmeldung nicht an.",
                SmtpCommandException c => $"{s.Host} lehnt die Mail ab: {c.Message}",
                _ => $"{s.Host}:{s.Port} ist nicht erreichbar: {e.Message}",
            }, e);
        }
    }

    private string SecretOf(Channel channel)
    {
        if (channel.Secret is null) return "";
        try { return secrets.Unprotect(channel.Secret); }
        catch (UserError e) { throw new UserError("Die Zugangsdaten des Kanals lassen sich nicht lesen, weil secret.key nicht dazu passt. Bitte neu eingeben.", e); }
    }

    /// <summary>One wrong address must not keep the mail from the others.</summary>
    private sealed class PatientRequest(MimeMessage mail) : SmtpSendRequest(mail)
    {
        public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response) { }
    }
}
