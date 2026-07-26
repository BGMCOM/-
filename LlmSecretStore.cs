using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace FundQuantDashboard;

public sealed class LlmSecretStore
{
    private readonly IDataProtector protector;
    private readonly string secretFilePath;
    private readonly SemaphoreSlim gate = new(1, 1);
    private Dictionary<string, string>? secrets;

    public LlmSecretStore(IDataProtectionProvider protectionProvider, IHostEnvironment environment)
    {
        protector = protectionProvider.CreateProtector("FundQuantDashboard.LlmApiKeys.v1");
        var dataDirectory = Path.Combine(environment.ContentRootPath, "Data");
        Directory.CreateDirectory(dataDirectory);
        secretFilePath = Path.Combine(dataDirectory, "llm-secrets.protected");
    }

    public async Task<string?> GetAsync(string providerId, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            return secrets!.GetValueOrDefault(providerId);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> ContainsAsync(string providerId, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            return secrets!.ContainsKey(providerId);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SetAsync(string providerId, string apiKey, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            secrets![providerId] = apiKey;
            await SaveAsync(cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task DeleteAsync(string providerId, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            if (secrets!.Remove(providerId))
            {
                await SaveAsync(cancellationToken);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (secrets is not null)
        {
            return;
        }

        if (!File.Exists(secretFilePath))
        {
            secrets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return;
        }

        try
        {
            var protectedPayload = await File.ReadAllTextAsync(secretFilePath, cancellationToken);
            var json = protector.Unprotect(protectedPayload);
            var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
            secrets = new Dictionary<string, string>(stored, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        {
            throw new InvalidDataException("本机保存的模型密钥无法解密，请删除后重新配置。", exception);
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(secrets);
        var protectedPayload = protector.Protect(json);
        var temporaryPath = secretFilePath + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporaryPath, protectedPayload, cancellationToken);
            File.Move(temporaryPath, secretFilePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
