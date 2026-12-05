using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HotelPOS.Contracts.Common;

namespace HotelPOS.Client.Services;

/// <summary>
/// Thin HTTP client over the existing API: absolute URLs from <see cref="IClientHost"/>, bearer token from
/// <see cref="WebAuthState"/>, envelope unwrapping, the Idempotency-Key header on writes, and one silent
/// refresh-and-retry on 401 (the same behaviour as the desktop's AuthDelegatingHandler).
/// </summary>
public sealed class WebApiClient
{
    private readonly HttpClient _http;
    private readonly IClientHost _host;
    private readonly WebAuthState _auth;

    private readonly ISecureTokenStore? _tokens;

    /// <param name="tokens">The device's secure store. When it holds this terminal's enrolled id and secret every call carries them (SEC-001, the same
    /// X-Device-Id / X-Device-Secret headers the hub handshake and the desktop use); no store (tests) or an unreadable one sends neither.</param>
    public WebApiClient(HttpClient http, IClientHost host, WebAuthState auth, ISecureTokenStore? tokens = null)
    {
        _http = http;
        _host = host;
        _auth = auth;
        _tokens = tokens;
    }

    public Task<ApiResult<T>> GetAsync<T>(string path, CancellationToken cancellationToken = default) =>
        SendAsync<T>(HttpMethod.Get, path, null, null, cancellationToken);

    public Task<ApiResult<T>> PostAsync<T>(string path, object? body, Guid? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        SendAsync<T>(HttpMethod.Post, path, body, idempotencyKey, cancellationToken);

    public Task<ApiResult<T>> PutAsync<T>(string path, object? body, Guid? idempotencyKey = null, CancellationToken cancellationToken = default) =>
        SendAsync<T>(HttpMethod.Put, path, body, idempotencyKey, cancellationToken);

    public Task<ApiResult<T>> DeleteAsync<T>(string path, CancellationToken cancellationToken = default) =>
        SendAsync<T>(HttpMethod.Delete, path, null, null, cancellationToken);

    /// <summary>A file answer (a PDF) rather than an envelope. Same bearer token and refresh-and-retry as every other call; an error comes back as the usual envelope.</summary>
    public async Task<ApiResult<byte[]>> GetBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        var session = _auth.SessionGeneration;
        var result = await GetBytesOnceAsync(path, cancellationToken);
        if (result.StatusCode == HttpStatusCode.Unauthorized && await _auth.RefreshIfUnchangedAsync(session))
        {
            result = await GetBytesOnceAsync(path, cancellationToken);
        }

        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _auth.SignOutLocallyAsync("Your session has ended. Sign in again.");
        }

        return result;
    }

    private async Task<ApiResult<byte[]>> GetBytesOnceAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _host.Resolve(path));
        await AddDeviceHeadersAsync(request);
        var token = await _auth.GetAccessTokenAsync();
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ApiResult<byte[]>.Fail(ErrorCodes.ConnectionUnavailable, "The server cannot be reached. Check the Wi-Fi and try again.");
        }

        using (response)
        {
            if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "application/pdf")
            {
                return ApiResult<byte[]>.Ok(await response.Content.ReadAsByteArrayAsync(cancellationToken), response.StatusCode);
            }

            var failed = await ReadAsync<object>(response, cancellationToken);
            return failed.Success
                ? ApiResult<byte[]>.Fail(ErrorCodes.ServerError, "The server did not send a PDF.", response.StatusCode)
                : ApiResult<byte[]>.Fail(failed.ErrorCode, failed.Message, failed.StatusCode, failed.Errors);
        }
    }

    /// <summary>
    /// Phase 15: a multipart/form-data upload (the menu import): one file plus plain form fields. The file is a byte array so the
    /// refresh-and-retry on 401 can send it again.
    /// </summary>
    public async Task<ApiResult<T>> UploadAsync<T>(string path, byte[] content, string fileName, string contentType, IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken = default)
    {
        var session = _auth.SessionGeneration;
        var result = await UploadOnceAsync<T>(path, content, fileName, contentType, fields, cancellationToken);
        if (result.StatusCode == HttpStatusCode.Unauthorized && await _auth.RefreshIfUnchangedAsync(session))
        {
            result = await UploadOnceAsync<T>(path, content, fileName, contentType, fields, cancellationToken);
        }

        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _auth.SignOutLocallyAsync("Your session has ended. Sign in again.");
        }

        return result;
    }

    private async Task<ApiResult<T>> UploadOnceAsync<T>(string path, byte[] content, string fileName, string contentType, IReadOnlyDictionary<string, string> fields, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
        {
            form.Add(new StringContent(value), name);
        }

        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);

        using var request = new HttpRequestMessage(HttpMethod.Post, _host.Resolve(path)) { Content = form };
        await AddDeviceHeadersAsync(request);
        var token = await _auth.GetAccessTokenAsync();
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ApiResult<T>.Fail(ErrorCodes.ConnectionUnavailable, "The server cannot be reached. Check the Wi-Fi and try again.");
        }

        using (response)
        {
            return await ReadAsync<T>(response, cancellationToken);
        }
    }

    /// <summary>A file answer of any type (a CSV or Excel export). An error comes back as the usual envelope.</summary>
    public async Task<ApiResult<byte[]>> DownloadAsync(string path, CancellationToken cancellationToken = default)
    {
        var session = _auth.SessionGeneration;
        var result = await DownloadOnceAsync(path, cancellationToken);
        if (result.StatusCode == HttpStatusCode.Unauthorized && await _auth.RefreshIfUnchangedAsync(session))
        {
            result = await DownloadOnceAsync(path, cancellationToken);
        }

        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _auth.SignOutLocallyAsync("Your session has ended. Sign in again.");
        }

        return result;
    }

    private async Task<ApiResult<byte[]>> DownloadOnceAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _host.Resolve(path));
        await AddDeviceHeadersAsync(request);
        var token = await _auth.GetAccessTokenAsync();
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ApiResult<byte[]>.Fail(ErrorCodes.ConnectionUnavailable, "The server cannot be reached. Check the Wi-Fi and try again.");
        }

        using (response)
        {
            if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType != "application/json")
            {
                return ApiResult<byte[]>.Ok(await response.Content.ReadAsByteArrayAsync(cancellationToken), response.StatusCode);
            }

            var failed = await ReadAsync<object>(response, cancellationToken);
            return failed.Success
                ? ApiResult<byte[]>.Fail(ErrorCodes.ServerError, "The server did not send a file.", response.StatusCode)
                : ApiResult<byte[]>.Fail(failed.ErrorCode, failed.Message, failed.StatusCode, failed.Errors);
        }
    }

    public async Task<ApiResult<T>> SendAsync<T>(HttpMethod method, string path, object? body, Guid? idempotencyKey, CancellationToken cancellationToken)
    {
        var session = _auth.SessionGeneration;
        var result = await SendOnceAsync<T>(method, path, body, idempotencyKey, cancellationToken);
        if (result.StatusCode == HttpStatusCode.Unauthorized && await _auth.RefreshIfUnchangedAsync(session))
        {
            result = await SendOnceAsync<T>(method, path, body, idempotencyKey, cancellationToken);
        }

        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _auth.SignOutLocallyAsync("Your session has ended. Sign in again.");
        }

        return result;
    }

    // SEC-001: the terminal's id and enrolled secret on every call. An unreadable keystore must not stop the app, so a failure sends neither header
    // (the server then decides: transition mode lets the call through, enforced mode refuses it with DEVICE_SECRET_INVALID).
    private async Task AddDeviceHeadersAsync(HttpRequestMessage request)
    {
        if (_tokens is null)
        {
            return;
        }

        try
        {
            var (deviceId, secret) = await _tokens.GetDeviceCredentialAsync();
            if (deviceId is { } id && !request.Headers.Contains(PosHeaders.DeviceId))
            {
                request.Headers.Add(PosHeaders.DeviceId, id.ToString());
            }

            if (!string.IsNullOrEmpty(secret) && !request.Headers.Contains(PosHeaders.DeviceSecret))
            {
                request.Headers.Add(PosHeaders.DeviceSecret, secret);
            }
        }
        catch (Exception)
        {
            // Keystore locked or cleared: send the call without the device headers.
        }
    }

    private async Task<ApiResult<T>> SendOnceAsync<T>(HttpMethod method, string path, object? body, Guid? idempotencyKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, _host.Resolve(path));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: PosJson.Options);
        }

        if (idempotencyKey is { } key)
        {
            request.Headers.Add(PosHeaders.IdempotencyKey, key.ToString());
        }

        await AddDeviceHeadersAsync(request);
        var token = await _auth.GetAccessTokenAsync();
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ApiResult<T>.Fail(ErrorCodes.ConnectionUnavailable, "The server cannot be reached. Check the Wi-Fi and try again.");
        }

        using (response)
        {
            return await ReadAsync<T>(response, cancellationToken);
        }
    }

    public static async Task<ApiResult<T>> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var replayed = response.Headers.Contains("Idempotent-Replayed");
        if (response.Content.Headers.ContentLength == 0 || response.StatusCode == HttpStatusCode.NoContent)
        {
            return response.IsSuccessStatusCode
                ? ApiResult<T>.Ok(default, response.StatusCode, replayed)
                : ApiResult<T>.Fail(ErrorCodes.ServerError, $"The server answered {(int)response.StatusCode}.", response.StatusCode);
        }

        if (!response.IsSuccessStatusCode)
        {
            // A refusal's data has its own shape (an AppendConflictDto, a ChairConflictDto...), never T: it is kept as raw JSON for the caller.
            ApiResponse<JsonElement>? refusal;
            try
            {
                refusal = await response.Content.ReadFromJsonAsync<ApiResponse<JsonElement>>(PosJson.Options, cancellationToken);
            }
            catch (JsonException)
            {
                refusal = null;
            }

            if (refusal is null)
            {
                return ApiResult<T>.Fail(ErrorCodes.ServerError, $"Unexpected answer from the server ({(int)response.StatusCode}).", response.StatusCode);
            }

            var firstError = refusal.Errors.FirstOrDefault();
            return ApiResult<T>.Fail(firstError?.Code ?? ErrorCodes.ServerError, refusal.Message ?? firstError?.Message ?? "The request failed.", response.StatusCode, refusal.Errors) with
            {
                ErrorData = refusal.Data.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : refusal.Data.Clone(),
            };
        }

        ApiResponse<T>? envelope;
        try
        {
            envelope = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(PosJson.Options, cancellationToken);
        }
        catch (JsonException)
        {
            envelope = null;
        }

        if (envelope is null)
        {
            return response.IsSuccessStatusCode
                ? ApiResult<T>.Ok(default, response.StatusCode, replayed)
                : ApiResult<T>.Fail(ErrorCodes.ServerError, $"Unexpected answer from the server ({(int)response.StatusCode}).", response.StatusCode);
        }

        if (envelope.Success)
        {
            return ApiResult<T>.Ok(envelope.Data, response.StatusCode, replayed);
        }

        var first = envelope.Errors.FirstOrDefault();
        return ApiResult<T>.Fail(first?.Code ?? ErrorCodes.ServerError, envelope.Message ?? first?.Message ?? "The request failed.", response.StatusCode, envelope.Errors);
    }
}
