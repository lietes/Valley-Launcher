using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Infrastructure.Storage;

namespace ValleyLauncher.Infrastructure.Nexus;

/// <summary>
/// Owns the personal API key lifecycle. The stored file is DPAPI-encrypted; the key is
/// never written to settings.json, the download queue, logs, or source.
/// </summary>
public sealed class NexusConnectionService : INexusConnection
{
    private readonly DpapiSecretStore _store;
    private readonly NexusRestClient _rest;
    private readonly object _sync = new();
    private NexusCredentials? _credentials;
    private NexusConnectionState _state = NexusConnectionState.NotConnected;
    private NexusUser? _user;
    private NexusRateLimitInfo _rateLimit = NexusRateLimitInfo.Unknown;
    private string? _lastError;

    public NexusConnectionService(DpapiSecretStore store, NexusRestClient rest)
    {
        _store = store;
        _rest = rest;
    }

    public NexusConnectionState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public NexusUser? User
    {
        get
        {
            lock (_sync)
            {
                return _user;
            }
        }
    }

    public NexusRateLimitInfo RateLimit
    {
        get
        {
            lock (_sync)
            {
                return _rateLimit;
            }
        }
    }

    public string? LastError
    {
        get
        {
            lock (_sync)
            {
                return _lastError;
            }
        }
    }

    /// <summary>Only for the download resolver; never exposed to the UI.</summary>
    internal string? ApiKey
    {
        get
        {
            lock (_sync)
            {
                return _credentials?.ApiKey;
            }
        }
    }

    public event EventHandler? Changed;

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            _lastError = null;
            if (!_store.Exists)
            {
                _credentials = null;
                _user = null;
                _state = NexusConnectionState.NotConnected;
                return Task.CompletedTask;
            }

            var credentials = _store.Load();
            if (credentials is null || string.IsNullOrWhiteSpace(credentials.ApiKey))
            {
                _credentials = null;
                _user = null;
                _state = NexusConnectionState.Invalid;
                _lastError = _store.LastError ?? "保存的凭据无法读取。";
            }
            else
            {
                _credentials = credentials;
                _user = credentials.ToUser();
                _state = NexusConnectionState.Connected;
            }
        }

        RaiseChanged();
        return Task.CompletedTask;
    }

    public async Task<NexusConnectResult> ConnectAsync(
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        var key = apiKey?.Trim() ?? string.Empty;
        if (key.Length == 0)
        {
            return NexusConnectResult.Fail(NexusErrorKind.Unauthorized, "请输入 Nexus API Key。");
        }

        if (key.Length < 10 || key.Contains(' ') || key.Contains('\n'))
        {
            return NexusConnectResult.Fail(NexusErrorKind.Unauthorized, "API Key 格式看起来不正确。");
        }

        try
        {
            var validation = await _rest.ValidateAsync(key, cancellationToken).ConfigureAwait(false);
            var credentials = new NexusCredentials(
                key,
                validation.User.UserId,
                validation.User.Name,
                validation.User.IsPremium,
                DateTimeOffset.UtcNow);

            if (!_store.Save(credentials))
            {
                return NexusConnectResult.Fail(
                    NexusErrorKind.Unknown,
                    _store.LastError ?? "无法保存凭据。");
            }

            lock (_sync)
            {
                _credentials = credentials;
                _user = validation.User;
                _state = NexusConnectionState.Connected;
                _rateLimit = validation.RateLimit;
                _lastError = null;
            }

            RaiseChanged();
            return NexusConnectResult.Ok(validation.User);
        }
        catch (NexusException ex)
        {
            lock (_sync)
            {
                _lastError = ex.Message;
                if (ex.Kind == NexusErrorKind.Unauthorized)
                {
                    _state = NexusConnectionState.Invalid;
                }
            }

            RaiseChanged();
            return NexusConnectResult.Fail(ex.Kind, ex.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                _lastError = "连接 Nexus 失败：" + ex.Message;
            }

            RaiseChanged();
            return NexusConnectResult.Fail(NexusErrorKind.Unknown, _lastError);
        }
    }

    public async Task<NexusConnectResult> RefreshAsync(CancellationToken cancellationToken = default)
    {
        string? key;
        lock (_sync)
        {
            key = _credentials?.ApiKey;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return NexusConnectResult.Fail(NexusErrorKind.Unauthorized, "尚未连接 Nexus 账户。");
        }

        try
        {
            var validation = await _rest.ValidateAsync(key, cancellationToken).ConfigureAwait(false);
            NexusCredentials? updated;
            lock (_sync)
            {
                updated = _credentials is null
                    ? null
                    : _credentials with
                    {
                        UserId = validation.User.UserId,
                        UserName = validation.User.Name,
                        IsPremium = validation.User.IsPremium,
                        SavedAt = DateTimeOffset.UtcNow
                    };

                if (updated is not null)
                {
                    _credentials = updated;
                    _user = validation.User;
                    _state = NexusConnectionState.Connected;
                    _rateLimit = validation.RateLimit;
                    _lastError = null;
                }
            }

            if (updated is not null)
            {
                _store.Save(updated);
            }

            RaiseChanged();
            return NexusConnectResult.Ok(validation.User);
        }
        catch (NexusException ex)
        {
            lock (_sync)
            {
                _lastError = ex.Message;
                if (ex.Kind is NexusErrorKind.Unauthorized or NexusErrorKind.Forbidden)
                {
                    _state = NexusConnectionState.Invalid;
                }
            }

            RaiseChanged();
            return NexusConnectResult.Fail(ex.Kind, ex.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                _lastError = "刷新 Nexus 账户失败：" + ex.Message;
            }

            RaiseChanged();
            return NexusConnectResult.Fail(NexusErrorKind.Unknown, _lastError ?? "刷新失败。");
        }
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        _store.Delete();
        lock (_sync)
        {
            _credentials = null;
            _user = null;
            _state = NexusConnectionState.NotConnected;
            _rateLimit = NexusRateLimitInfo.Unknown;
            _lastError = null;
        }

        RaiseChanged();
        return Task.CompletedTask;
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
