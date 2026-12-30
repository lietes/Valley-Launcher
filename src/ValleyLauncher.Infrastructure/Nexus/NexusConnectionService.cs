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
    private readonly object _storeLock = new();
    private readonly object _sync = new();
    private long _generation;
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
        lock (_storeLock)
        {
            lock (_sync)
            {
                _generation++;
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

        long startGen;
        lock (_sync)
        {
            startGen = _generation;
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

            lock (_storeLock)
            {
                lock (_sync)
                {
                    if (_generation != startGen)
                    {
                        return NexusConnectResult.Fail(NexusErrorKind.Unknown, "账户状态已变更，请重试。");
                    }

                    if (!_store.Save(credentials))
                    {
                        return NexusConnectResult.Fail(
                            NexusErrorKind.Unknown,
                            _store.LastError ?? "无法保存凭据。");
                    }

                    _credentials = credentials;
                    _user = validation.User;
                    _state = NexusConnectionState.Connected;
                    _rateLimit = validation.RateLimit;
                    _lastError = null;
                    _generation++;
                }
            }

            RaiseChanged();
            return NexusConnectResult.Ok(validation.User);
        }
        catch (NexusException ex)
        {
            lock (_sync)
            {
                if (_generation == startGen)
                {
                    _lastError = ex.Message;
                    if (ex.Kind == NexusErrorKind.Unauthorized
                        && _credentials is not null
                        && string.Equals(_credentials.ApiKey, key, StringComparison.Ordinal))
                    {
                        _state = NexusConnectionState.Invalid;
                    }
                }
            }

            RaiseChanged();
            return NexusConnectResult.Fail(ex.Kind, ex.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            const string timeoutMessage = "连接 Nexus 超时，请稍后重试。";
            lock (_sync)
            {
                if (_generation == startGen)
                {
                    _lastError = timeoutMessage;
                }
            }

            RaiseChanged();
            return NexusConnectResult.Fail(NexusErrorKind.Timeout, timeoutMessage);
        }
        catch (Exception ex)
        {
            var message = "连接 Nexus 失败：" + ex.Message;
            lock (_sync)
            {
                if (_generation == startGen)
                {
                    _lastError = message;
                }
            }

            RaiseChanged();
            return NexusConnectResult.Fail(NexusErrorKind.Unknown, message);
        }
    }

    public async Task<NexusConnectResult> RefreshAsync(CancellationToken cancellationToken = default)
    {
        string? key;
        long gen;
        lock (_sync)
        {
            key = _credentials?.ApiKey;
            gen = _generation;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return NexusConnectResult.Fail(NexusErrorKind.Unauthorized, "尚未连接 Nexus 账户。");
        }

        try
        {
            var validation = await _rest.ValidateAsync(key, cancellationToken).ConfigureAwait(false);
            lock (_storeLock)
            {
                lock (_sync)
                {
                    if (_generation != gen
                        || _credentials is null
                        || !string.Equals(_credentials.ApiKey, key, StringComparison.Ordinal))
                    {
                        return NexusConnectResult.Fail(NexusErrorKind.Unknown, "账户状态已变更。");
                    }

                    var updated = _credentials with
                    {
                        UserId = validation.User.UserId,
                        UserName = validation.User.Name,
                        IsPremium = validation.User.IsPremium,
                        SavedAt = DateTimeOffset.UtcNow
                    };

                    _store.Save(updated);
                    _credentials = updated;
                    _user = validation.User;
                    _state = NexusConnectionState.Connected;
                    _rateLimit = validation.RateLimit;
                    _lastError = null;
                }
            }

            RaiseChanged();
            return NexusConnectResult.Ok(validation.User);
        }
        catch (NexusException ex)
        {
            lock (_sync)
            {
                if (_generation == gen
                    && _credentials is not null
                    && string.Equals(_credentials.ApiKey, key, StringComparison.Ordinal))
                {
                    _lastError = ex.Message;
                    if (ex.Kind is NexusErrorKind.Unauthorized or NexusErrorKind.Forbidden)
                    {
                        _state = NexusConnectionState.Invalid;
                    }
                }
            }

            RaiseChanged();
            return NexusConnectResult.Fail(ex.Kind, ex.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            const string timeoutMessage = "刷新 Nexus 账户超时，请稍后重试。";
            lock (_sync)
            {
                if (_generation == gen)
                {
                    _lastError = timeoutMessage;
                }
            }

            RaiseChanged();
            return NexusConnectResult.Fail(NexusErrorKind.Timeout, timeoutMessage);
        }
        catch (Exception ex)
        {
            var message = "刷新 Nexus 账户失败：" + ex.Message;
            lock (_sync)
            {
                if (_generation == gen)
                {
                    _lastError = message;
                }
            }

            RaiseChanged();
            return NexusConnectResult.Fail(NexusErrorKind.Unknown, message);
        }
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        lock (_storeLock)
        {
            lock (_sync)
            {
                _generation++;
                _store.Delete();
                _credentials = null;
                _user = null;
                _state = NexusConnectionState.NotConnected;
                _rateLimit = NexusRateLimitInfo.Unknown;
                _lastError = null;
            }
        }

        RaiseChanged();
        return Task.CompletedTask;
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
