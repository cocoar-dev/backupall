using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace Backupall;

/// <summary>Talks to a storage that speaks S3, such as SeaweedFS, Garage, Hetzner or Amazon.</summary>
public static class S3
{
    public static AmazonS3Client Connect(string address, string? region, string accessKey, string secret) => new(new BasicAWSCredentials(accessKey, secret), new AmazonS3Config
    {
        ServiceURL = address, AuthenticationRegion = string.IsNullOrWhiteSpace(region) ? "us-east-1" : region, ForcePathStyle = true,
        // Not every server knows the checksums that Amazon added later. What was read is checked here anyway.
        RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED, ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        ConnectTimeout = TimeSpan.FromSeconds(10), Timeout = TimeSpan.FromMinutes(5), MaxErrorRetry = 3,
    });

    public static async Task<IReadOnlyList<string>> Buckets(IAmazonS3 s3, CancellationToken ct) =>
        await Call("Die Liste der Buckets", async () => (await s3.ListBucketsAsync(ct)).Buckets?.Select(b => b.BucketName).Order(StringComparer.Ordinal).ToList() ?? []);

    public static async Task<List<S3Object>> Objects(IAmazonS3 s3, string bucket, string prefix, CancellationToken ct, int? limit = null)
    {
        var all = new List<S3Object>();
        var request = new ListObjectsV2Request { BucketName = bucket, Prefix = prefix, MaxKeys = limit ?? 1000 };
        while (true)
        {
            var page = await Call($"Der Inhalt von „{bucket}“", () => s3.ListObjectsV2Async(request, ct));
            all.AddRange(page.S3Objects ?? []);
            if (page.IsTruncated != true || limit is not null) return all;
            // Going on without a new place to start from would never end.
            if (string.IsNullOrEmpty(page.NextContinuationToken) || page.NextContinuationToken == request.ContinuationToken) throw new UserError($"Der Server liefert den Inhalt von „{bucket}“ nicht vollständig.");
            request.ContinuationToken = page.NextContinuationToken;
        }
    }

    public static async Task<T> Call<T>(string what, Func<Task<T>> work)
    {
        try { return await work(); }
        catch (Exception e) when (e is AmazonServiceException or AmazonClientException or HttpRequestException or IOException or TimeoutException) { throw Explain(what, e); }
    }

    public static UserError Explain(string what, Exception e) => new(e switch
    {
        AmazonS3Exception { ErrorCode: "InvalidAccessKeyId" } => "Der Server kennt diesen Zugangsschlüssel nicht.",
        AmazonS3Exception { ErrorCode: "SignatureDoesNotMatch" } => "Der geheime Schlüssel passt nicht zum Zugangsschlüssel.",
        AmazonS3Exception { ErrorCode: "RequestTimeTooSkewed" } => "Die Uhren von Server und App gehen zu weit auseinander.",
        AmazonS3Exception { ErrorCode: "NoSuchBucket" } => $"{what}: Diesen Bucket gibt es nicht.",
        AmazonS3Exception { StatusCode: HttpStatusCode.Forbidden } => $"{what}: Der Server lehnt den Zugriff ab. Dem Zugangsschlüssel fehlen Rechte.",
        AmazonS3Exception { StatusCode: not 0 } s => $"{what}: Der Server antwortet mit einem Fehler ({(int)s.StatusCode} {s.ErrorCode}). {s.Message}".TrimEnd(),
        HttpRequestException or IOException or TimeoutException or AmazonServiceException => $"Der S3-Server ist nicht erreichbar: {(e.InnerException ?? e).Message}",
        _ => $"{what}: {e.Message}",
    }, e);
}
