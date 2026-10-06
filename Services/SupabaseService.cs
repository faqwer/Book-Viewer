using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Book_Viewer.Services;

public sealed class SupabaseException : Exception
{
    public SupabaseException(
        string message,
        HttpStatusCode status = 0,
        string code = "")
        : base(message)
    {
        Status = status;
        Code = code;
    }

    public HttpStatusCode Status { get; }

    public string Code { get; }
}


// refresh token이 만료·폐기되어 다시 로그인해야 하는 상태
public sealed class SessionExpiredException : Exception
{
}


// Supabase의 Auth(GoTrue) · PostgREST · Storage는 전부 평범한 REST다.
// 공식 C# SDK는 버전마다 네임스페이스가 바뀌어 옛 예제가 그대로 안 붙고
// 여기서 쓰는 기능도 몇 개 안 되므로 HttpClient로 직접 호출한다.
public sealed class SupabaseService
{
    public static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

    private readonly HttpClient _http =
        new()
        {
            BaseAddress =
                SupabaseConfig.IsConfigured
                    ? new Uri(SupabaseConfig.Url.TrimEnd('/') + "/")
                    : null,

            Timeout = TimeSpan.FromSeconds(30)
        };

    public SupabaseSession? Session { get; private set; }

    public bool IsSignedIn => Session != null;


    // =========================================================
    // AUTH
    // =========================================================

    public bool RestoreSession()
    {
        Session = SessionStore.Load();

        return Session != null;
    }


    public async Task SignInAsync(
        string email,
        string password)
    {
        TokenResponse token =
            await PostAuthAsync<TokenResponse>(
                "auth/v1/token?grant_type=password",
                new { email, password });

        SetSession(token);
    }


    // false = 확인 메일을 보냈고 아직 세션이 없음
    public async Task<bool> SignUpAsync(
        string email,
        string password)
    {
        // 이메일 확인이 켜져 있으면 세션 없이 user만 돌아온다
        TokenResponse token =
            await PostAuthAsync<TokenResponse>(
                "auth/v1/signup",
                new { email, password });

        if (string.IsNullOrEmpty(token.AccessToken))
        {
            return false;
        }

        SetSession(token);

        return true;
    }


    public async Task SignOutAsync()
    {
        try
        {
            if (Session != null)
            {
                using var request =
                    new HttpRequestMessage(
                        HttpMethod.Post,
                        "auth/v1/logout");

                Authorize(request, Session.AccessToken);

                using var _ =
                    await _http.SendAsync(request);
            }
        }
        catch
        {
            // 서버 측 폐기에 실패해도 로컬 로그아웃은 진행한다
        }

        Session = null;

        SessionStore.Clear();
    }


    private async Task EnsureFreshTokenAsync()
    {
        if (Session == null)
            throw new SessionExpiredException();

        if (Session.ExpiresAt - DateTime.UtcNow > TimeSpan.FromMinutes(2))
            return;

        await RefreshAsync();
    }


    private async Task RefreshAsync()
    {
        if (Session == null)
            throw new SessionExpiredException();

        TokenResponse token;

        try
        {
            token =
                await PostAuthAsync<TokenResponse>(
                    "auth/v1/token?grant_type=refresh_token",
                    new { refresh_token = Session.RefreshToken });
        }
        catch (SupabaseException ex)
            when (ex.Status is HttpStatusCode.BadRequest
                            or HttpStatusCode.Unauthorized
                            or HttpStatusCode.Forbidden)
        {
            // 네트워크 오류가 아니라 서버가 토큰을 거부한 경우만 세션을 버린다
            Session = null;

            SessionStore.Clear();

            throw new SessionExpiredException();
        }

        SetSession(token);
    }


    private void SetSession(TokenResponse token)
    {
        Session = new SupabaseSession
        {
            AccessToken = token.AccessToken,
            RefreshToken = token.RefreshToken,
            ExpiresAt = DateTime.UtcNow.AddSeconds(token.ExpiresIn),
            UserId = token.User?.Id ?? "",
            Email = token.User?.Email ?? ""
        };

        SessionStore.Save(Session);
    }


    private async Task<T> PostAuthAsync<T>(
        string path,
        object body)
    {
        using var request =
            new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent(body)
            };

        Authorize(request, null);

        using HttpResponseMessage response =
            await _http.SendAsync(request);

        await ThrowIfFailedAsync(response);

        string json =
            await response.Content.ReadAsStringAsync();

        return JsonSerializer.Deserialize<T>(json, Json)!;
    }


    private sealed class TokenResponse
    {
        public string AccessToken { get; set; } = "";

        public string RefreshToken { get; set; } = "";

        public int ExpiresIn { get; set; }

        public AuthUser? User { get; set; }
    }


    private sealed class AuthUser
    {
        public string Id { get; set; } = "";

        public string Email { get; set; } = "";
    }


    // =========================================================
    // POSTGREST
    // =========================================================

    public async Task<List<T>> SelectAsync<T>(
        string table,
        string query)
    {
        using HttpResponseMessage response =
            await SendAsync(() =>
                new HttpRequestMessage(
                    HttpMethod.Get,
                    $"rest/v1/{table}?{query}"));

        string json =
            await response.Content.ReadAsStringAsync();

        return JsonSerializer.Deserialize<List<T>>(json, Json) ?? new();
    }


    // 기본 키가 겹치면 갱신, 없으면 삽입
    public async Task UpsertAsync(
        string table,
        object rows)
    {
        using HttpResponseMessage _ =
            await SendAsync(() =>
            {
                var request =
                    new HttpRequestMessage(
                        HttpMethod.Post,
                        $"rest/v1/{table}")
                    {
                        Content = JsonContent(rows)
                    };

                request.Headers.Add(
                    "Prefer",
                    "resolution=merge-duplicates,return=minimal");

                return request;
            });
    }


    public async Task InsertAsync(
        string table,
        object row)
    {
        using HttpResponseMessage _ =
            await SendAsync(() =>
            {
                var request =
                    new HttpRequestMessage(
                        HttpMethod.Post,
                        $"rest/v1/{table}")
                    {
                        Content = JsonContent(row)
                    };

                request.Headers.Add("Prefer", "return=minimal");

                return request;
            });
    }


    public async Task UpdateAsync(
        string table,
        string filter,
        object patch)
    {
        using HttpResponseMessage _ =
            await SendAsync(() =>
            {
                var request =
                    new HttpRequestMessage(
                        HttpMethod.Patch,
                        $"rest/v1/{table}?{filter}")
                    {
                        Content = JsonContent(patch)
                    };

                request.Headers.Add("Prefer", "return=minimal");

                return request;
            });
    }


    public async Task RpcAsync(
        string function,
        object args)
    {
        using HttpResponseMessage _ =
            await SendAsync(() =>
                new HttpRequestMessage(
                    HttpMethod.Post,
                    $"rest/v1/rpc/{function}")
                {
                    Content = JsonContent(args)
                });
    }


    // 값을 돌려주는 함수. text를 돌려주면 "..." 또는 null이 온다
    public async Task<T?> RpcAsync<T>(
        string function,
        object args)
    {
        using HttpResponseMessage response =
            await SendAsync(() =>
                new HttpRequestMessage(
                    HttpMethod.Post,
                    $"rest/v1/rpc/{function}")
                {
                    Content = JsonContent(args)
                });

        string json =
            await response.Content.ReadAsStringAsync();

        return string.IsNullOrWhiteSpace(json)
            ? default
            : JsonSerializer.Deserialize<T>(json, Json);
    }


    // =========================================================
    // STORAGE
    // =========================================================

    public async Task DeleteObjectAsync(
        string path)
    {
        using HttpResponseMessage _ =
            await SendAsync(() =>
                new HttpRequestMessage(
                    HttpMethod.Delete,
                    $"storage/v1/object/{SupabaseConfig.ContentBucket}/{path}"));
    }



    public async Task UploadAsync(
        string path,
        byte[] content)
    {
        using HttpResponseMessage _ =
            await SendAsync(() =>
            {
                var body = new ByteArrayContent(content);

                body.Headers.ContentType =
                    new MediaTypeHeaderValue("text/plain")
                    {
                        CharSet = "utf-8"
                    };

                var request =
                    new HttpRequestMessage(
                        HttpMethod.Post,
                        $"storage/v1/object/{SupabaseConfig.ContentBucket}/{path}")
                    {
                        Content = body
                    };

                request.Headers.Add("x-upsert", "true");

                return request;
            });
    }


    public async Task<byte[]> DownloadAsync(
        string path)
    {
        using HttpResponseMessage response =
            await SendAsync(() =>
                new HttpRequestMessage(
                    HttpMethod.Get,
                    $"storage/v1/object/authenticated/{SupabaseConfig.ContentBucket}/{path}"));

        return await response.Content.ReadAsByteArrayAsync();
    }


    // =========================================================
    // TRANSPORT
    // =========================================================

    // HttpRequestMessage는 한 번만 보낼 수 있어서 팩토리로 받는다 (401 재시도용)
    private async Task<HttpResponseMessage> SendAsync(
        Func<HttpRequestMessage> build)
    {
        await EnsureFreshTokenAsync();

        HttpResponseMessage response =
            await SendOnceAsync(build);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();

            await RefreshAsync();

            response = await SendOnceAsync(build);
        }

        try
        {
            await ThrowIfFailedAsync(response);
        }
        catch
        {
            response.Dispose();
            throw;
        }

        return response;
    }


    private async Task<HttpResponseMessage> SendOnceAsync(
        Func<HttpRequestMessage> build)
    {
        using HttpRequestMessage request = build();

        Authorize(request, Session?.AccessToken);

        return await _http.SendAsync(request);
    }


    private static void Authorize(
        HttpRequestMessage request,
        string? accessToken)
    {
        request.Headers.Add("apikey", SupabaseConfig.AnonKey);

        if (!string.IsNullOrEmpty(accessToken))
        {
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", accessToken);
        }
    }


    private static StringContent JsonContent(object body)
    {
        return new StringContent(
            JsonSerializer.Serialize(body, Json),
            Encoding.UTF8,
            "application/json");
    }


    private static async Task ThrowIfFailedAsync(
        HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        string body = "";

        try
        {
            body = await response.Content.ReadAsStringAsync();
        }
        catch
        {
        }

        string message = body;
        string code = "";

        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);

            JsonElement root = doc.RootElement;

            // GoTrue · PostgREST · Storage가 저마다 다른 필드를 쓴다
            foreach (string key in new[] { "error_description", "msg", "message", "error" })
            {
                if (root.TryGetProperty(key, out JsonElement value) &&
                    value.ValueKind == JsonValueKind.String)
                {
                    message = value.GetString() ?? message;
                    break;
                }
            }

            foreach (string key in new[] { "error_code", "code" })
            {
                if (root.TryGetProperty(key, out JsonElement value))
                {
                    code = value.ToString();
                    break;
                }
            }
        }
        catch
        {
        }

        throw new SupabaseException(
            string.IsNullOrWhiteSpace(message)
                ? $"HTTP {(int)response.StatusCode}"
                : message,
            response.StatusCode,
            code);
    }
}
