using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockFlow.Application;

namespace StockFlow.Infrastructure.Storage;

/// <summary>Local filesystem image storage used as a lightweight development fallback when S3/MinIO is not enabled.</summary>
public sealed class LocalImageStorageService : IImageStorageService
{
    private readonly string _uploadsDirectory;

    public LocalImageStorageService(IOptions<StorageSettings> options)
    {
        var configured = options.Value.LocalRootPath;
        _uploadsDirectory = Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(Directory.GetCurrentDirectory(), string.IsNullOrWhiteSpace(configured) ? "uploads" : configured);
    }

    public async Task<string> UploadAsync(Stream content, string fileName, string contentType, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_uploadsDirectory);
        var safeFileName = Path.GetFileName(fileName);
        var fullPath = Path.Combine(_uploadsDirectory, safeFileName);

        await using var target = File.Create(fullPath);
        await content.CopyToAsync(target, ct);

        return $"/uploads/{safeFileName}";
    }
}

/// <summary>S3-compatible object storage service supporting MinIO, AWS S3, Cloudflare R2, and DigitalOcean Spaces.</summary>
public sealed class S3ImageStorageService : IImageStorageService, IDisposable
{
    private readonly StorageSettings _settings;
    private readonly AmazonS3Client _s3Client;
    private readonly ILogger<S3ImageStorageService> _logger;
    private readonly SemaphoreSlim _bucketInitLock = new(1, 1);
    private volatile bool _bucketReady;

    public S3ImageStorageService(IOptions<StorageSettings> options, ILogger<S3ImageStorageService> logger)
    {
        _settings = options.Value;
        _logger = logger;

        if (string.IsNullOrWhiteSpace(_settings.BucketName))
            throw new InvalidOperationException("Storage:BucketName is required when Storage:Provider is S3.");

        var config = new AmazonS3Config
        {
            ForcePathStyle = _settings.ForcePathStyle,
            AuthenticationRegion = string.IsNullOrWhiteSpace(_settings.Region) ? "us-east-1" : _settings.Region
        };

        if (!string.IsNullOrWhiteSpace(_settings.Endpoint))
        {
            config.ServiceURL = _settings.Endpoint;
            config.UseHttp = _settings.Endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        }

        _s3Client = !string.IsNullOrWhiteSpace(_settings.AccessKey) && !string.IsNullOrWhiteSpace(_settings.SecretKey)
            ? new AmazonS3Client(new BasicAWSCredentials(_settings.AccessKey, _settings.SecretKey), config)
            : new AmazonS3Client(config);
    }

    public async Task<string> UploadAsync(Stream content, string fileName, string contentType, CancellationToken ct = default)
    {
        await EnsureBucketReadyAsync(ct);

        var safeKey = Path.GetFileName(fileName);
        var request = new PutObjectRequest
        {
            BucketName = _settings.BucketName,
            Key = safeKey,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false
        };

        await _s3Client.PutObjectAsync(request, ct);

        return BuildPublicUrl(safeKey);
    }

    public string BuildPublicUrl(string key)
    {
        if (!string.IsNullOrWhiteSpace(_settings.PublicBaseUrl))
            return $"{_settings.PublicBaseUrl.TrimEnd('/')}/{key}";

        if (!string.IsNullOrWhiteSpace(_settings.Endpoint))
            return $"{_settings.Endpoint.TrimEnd('/')}/{_settings.BucketName}/{key}";

        return $"https://{_settings.BucketName}.s3.{_settings.Region}.amazonaws.com/{key}";
    }

    private async Task EnsureBucketReadyAsync(CancellationToken ct)
    {
        if (_bucketReady || !_settings.AutoCreateBucket)
            return;

        await _bucketInitLock.WaitAsync(ct);
        try
        {
            if (_bucketReady)
                return;

            var exists = await AmazonS3Util.DoesS3BucketExistV2Async(_s3Client, _settings.BucketName);
            if (!exists)
            {
                await _s3Client.PutBucketAsync(new PutBucketRequest
                {
                    BucketName = _settings.BucketName
                }, ct);

                if (_logger.IsEnabled(LogLevel.Information))
                    _logger.LogInformation("Created S3 bucket {BucketName}.", _settings.BucketName);
            }

            if (_settings.AutoSetPublicReadPolicy)
            {
                var policy = $$"""
                {
                  "Version": "2012-10-17",
                  "Statement": [
                    {
                      "Sid": "PublicReadProductImages",
                      "Effect": "Allow",
                      "Principal": "*",
                      "Action": ["s3:GetObject"],
                      "Resource": ["arn:aws:s3:::{{_settings.BucketName}}/*"]
                    }
                  ]
                }
                """;
                await _s3Client.PutBucketPolicyAsync(new PutBucketPolicyRequest
                {
                    BucketName = _settings.BucketName,
                    Policy = policy
                }, ct);
            }

            _bucketReady = true;
        }
        finally
        {
            _bucketInitLock.Release();
        }
    }

    public void Dispose()
    {
        _s3Client.Dispose();
        _bucketInitLock.Dispose();
    }
}
