using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GMessages.Protocol.Auth;
using GMessages.Protocol.Events;
using GMessages.Protocol.Http;
using GMessages.Protocol.PbLite;
using GMessages.Protocol.Proto;
using GMessages.Protocol.Session;
using GMessages.Protocol.Tests.Fakes;
using GMessages.Protocol.Tests.Session;
using Google.Protobuf;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GMessages.Protocol.Tests.Auth;

/// <summary>
/// Checks <see cref="TokenRefresher"/> against the Go <c>refreshAuthToken</c> with <c>refresh.json</c>.
/// </summary>
/// <remarks>
/// The refresh request holds a random request ID, the current time and a random ECDSA signature. The test verifies
/// the Go signature with the golden public key. Then it copies those 3 fields from the Go request into the C# request.
/// After that, it compares the rest exactly. It verifies the C# signature separately.
/// See <see href="https://github.com/mautrix/gmessages/blob/ba33f4875a491f5cb47db8a6baf42a8869f5f383/pkg/libgm/client.go"/>.
/// </remarks>
[TestClass]
public class TokenRefresherTests
{
    private sealed record Rig(TokenRefresher Refresher, AuthData Auth, FakeHttpHandler Handler, SignalingTimeProvider Time, List<object> Events);

    private static Rig CreateRig(TimeSpan timeLeft, long ttl = 3600000000, ILogger? log = null)
    {
        AuthData auth = AuthDataGoldenTests.BuildGolden();
        var time      = new SignalingTimeProvider();
        var handler   = new FakeHttpHandler { Time = time };
        handler.Respond = (_, _) => FakeHttpHandler.Response(HttpStatusCode.OK, "application/json+protobuf", PbLiteSerializer.Serialize(new RegisterRefreshResponse
        {
            TokenData = new TokenData { TachyonAuthToken = ByteString.CopyFromUtf8("new-tachyon"), TTL = ttl },
        }));
        auth.TachyonExpiry = time.GetUtcNow() + timeLeft;

        var http      = new GmHttpClient(new HttpClient(handler), new HttpClient(handler), auth.Cookies, time, NullLogger.Instance);
        var refresher = new TokenRefresher(http, auth, GmEndpoints.Production, time, log ?? NullLogger.Instance);
        var events    = new List<object>();
        refresher.EventRaised += events.Add;
        return new Rig(refresher, auth, handler, time, events);
    }

    private static bool Verifies(AuthData auth, RegisterRefreshRequest request)
    {
        using ECDsa key = auth.RefreshKey.ToECDsa();
        byte[] signed   = Encoding.UTF8.GetBytes(request.MessageAuth.RequestID + ":" + request.UnixTimestamp.ToString(CultureInfo.InvariantCulture));
        return key.VerifyData(signed, request.Signature.ToByteArray(), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    /// <summary>
    /// With 30 minutes left, the request is the same as the Go request after the copy of the random fields. Both signatures verify.
    /// </summary>
    [TestMethod]
    public async Task Refresh_RequestMatchesGo_AndGoSignatureVerifies()
    {
        JsonElement go = Golden.Load("refresh").GetProperty("request");
        Rig rig        = CreateRig(TimeSpan.FromMinutes(30));

        await rig.Refresher.RefreshIfNeededAsync(CancellationToken.None);

        var goReq  = PbLiteSerializer.Deserialize<RegisterRefreshRequest>(Encoding.UTF8.GetBytes(go.GetProperty("bodyText").GetString()!));
        var csReq  = PbLiteSerializer.Deserialize<RegisterRefreshRequest>(rig.Handler.Requests[0].Body);
        Assert.IsTrue(Verifies(rig.Auth, goReq), "Go signature");
        Assert.IsTrue(Verifies(rig.Auth, csReq), "C# signature");
        Assert.AreEqual(rig.Time.GetUtcNow().ToUnixTimeMilliseconds() * 1000, csReq.UnixTimestamp);

        // The request ID, the timestamp and the signature are random, so the test copies them from Go.
        csReq.MessageAuth.RequestID = goReq.MessageAuth.RequestID;
        csReq.UnixTimestamp         = goReq.UnixTimestamp;
        csReq.Signature             = goReq.Signature;
        Assert.AreEqual(go.GetProperty("bodyText").GetString(), Encoding.UTF8.GetString(PbLiteSerializer.Serialize(csReq)));
        Assert.AreEqual(go.GetProperty("url").GetString(), rig.Handler.Requests[0].Url);
    }

    /// <summary>
    /// A refresh stores the token, expiry and TTL as 1 new value. The text of that value never shows the token.
    /// This check is C#-only. The refresher does 1 swap, so a concurrent save cannot tear the values.
    /// </summary>
    [TestMethod]
    public async Task Refresh_SwapsTokenExpiryAndTtlAsOneValue()
    {
        Rig rig              = CreateRig(TimeSpan.FromMinutes(30));
        TachyonToken before  = rig.Auth.Tachyon;

        await rig.Refresher.RefreshIfNeededAsync(CancellationToken.None);

        TachyonToken after = rig.Auth.Tachyon;
        Assert.AreNotSame(before, after);
        CollectionAssert.AreEqual("new-tachyon"u8.ToArray(), after.Token);
        Assert.AreEqual(rig.Time.GetUtcNow() + TimeSpan.FromHours(1), after.Expiry);
        Assert.AreEqual(3600000000, after.TtlMicros);
        Assert.IsFalse(after.ToString().Contains("new-tachyon", StringComparison.Ordinal));
        Assert.IsFalse(after.ToString().Contains("Byte", StringComparison.Ordinal), "no array type name either");
    }

    /// <summary>
    /// With 2 hours left, the refresher sends nothing, as in Go.
    /// </summary>
    [TestMethod]
    public async Task Refresh_NotNeededAt2h_NoRequest()
    {
        Rig rig = CreateRig(TimeSpan.FromHours(2));

        await rig.Refresher.RefreshIfNeededAsync(CancellationToken.None);

        Assert.AreEqual(Golden.Load("refresh").GetProperty("requestsAt2h").GetInt32(), rig.Handler.Requests.Count);
        Assert.AreEqual(0, rig.Events.Count);
    }

    /// <summary>
    /// A TTL of 0 means 24 hours. The refresher uses each other TTL without a change. The expiry, TTL, token and event are the same as in Go.
    /// </summary>
    [TestMethod]
    public async Task Refresh_TtlHandling_MatchesGo()
    {
        foreach (JsonProperty testCase in Golden.Load("refresh").GetProperty("ttl").EnumerateObject())
        {
            Rig rig = CreateRig(TimeSpan.FromMinutes(30), long.Parse(testCase.Name, CultureInfo.InvariantCulture));
            DateTimeOffset before = rig.Time.GetUtcNow();

            await rig.Refresher.RefreshIfNeededAsync(CancellationToken.None);

            Assert.AreEqual(testCase.Value.GetProperty("expiryOffsetSeconds").GetDouble(), (rig.Auth.TachyonExpiry - before).TotalSeconds, testCase.Name);
            Assert.AreEqual(testCase.Value.GetProperty("tachyonTTL").GetInt64(), rig.Auth.TachyonTtlMicros, testCase.Name);
            Assert.AreEqual(testCase.Value.GetProperty("tokenHex").GetString(), Convert.ToHexStringLower(rig.Auth.TachyonAuthToken!), testCase.Name);
            CollectionAssert.AreEqual(testCase.Value.GetProperty("events").EnumerateArray().Select(name => name.GetString()).ToArray(), rig.Events.Select(raised => raised.GetType().Name).ToArray(), testCase.Name);
            Assert.IsInstanceOfType<AuthTokenRefreshed>(rig.Events[0]);
        }
    }

    /// <summary>
    /// A refresh writes the new expiry and TTL to the log, but never the token or its base64.
    /// </summary>
    [TestMethod]
    public async Task Refresh_LogsExpiryAndTtl_NeverToken()
    {
        var log = new CollectingLogger();
        Rig rig = CreateRig(TimeSpan.FromMinutes(30), log: log);
        rig.Handler.Respond = (_, _) => FakeHttpHandler.Response(HttpStatusCode.OK, "application/json+protobuf", PbLiteSerializer.Serialize(new RegisterRefreshResponse
        {
            TokenData = new TokenData { TachyonAuthToken = ByteString.CopyFromUtf8("tok-123"), TTL = 3600000000 },
        }));

        await rig.Refresher.RefreshIfNeededAsync(CancellationToken.None);

        string expected = $"Tachyon token valid until {rig.Auth.TachyonExpiry:o} (TTL 01:00:00)";
        CollectionAssert.Contains(log.Messages, expected);
        Assert.IsFalse(log.Messages.Any(m => m.Contains("tok-123", StringComparison.Ordinal) || m.Contains(Convert.ToBase64String("tok-123"u8), StringComparison.Ordinal)));
    }

    /// <summary>
    /// A refused refresh writes the error type and the HTTP status to the log.
    /// </summary>
    [TestMethod]
    public async Task Refresh_Failure_LogsStatus()
    {
        var log = new CollectingLogger();
        Rig rig = CreateRig(TimeSpan.FromMinutes(30), log: log);
        rig.Handler.Respond = (_, _) => FakeHttpHandler.Response(HttpStatusCode.BadRequest);

        await Assert.ThrowsAsync<GmRequestException>(() => rig.Refresher.RefreshIfNeededAsync(CancellationToken.None));

        CollectionAssert.Contains(log.Messages, "Token refresh failed: GmRequestException HTTP 400");
    }

    /// <summary>
    /// Each failure is fatal here exactly when it is fatal in Go.
    /// </summary>
    [TestMethod]
    public async Task IsFatal_MatchesGo()
    {
        foreach (JsonElement testCase in Golden.Load("refresh").GetProperty("isFatal").EnumerateArray())
        {
            string name = testCase.GetProperty("name").GetString()!;
            int status  = testCase.GetProperty("status").GetInt32();
            Rig rig     = CreateRig(TimeSpan.FromMinutes(30));
            rig.Handler.Respond = (_, _) => status == 0
                ? throw new HttpRequestException("golden network error")
                : FakeHttpHandler.Response((HttpStatusCode)status, testCase.GetProperty("contentType").GetString() is { Length: > 0 } contentType ? contentType : null, Golden.Hex(testCase.GetProperty("bodyHex")));

            // The client retries a 5xx with waits on the fake clock. The test moves the clock past each wait.
            Task refresh = rig.Refresher.RefreshIfNeededAsync(CancellationToken.None);
            for (int i = 0; !refresh.IsCompleted && i < 200; i++)
            {
                if (await rig.Time.TimerCreated.WaitAsync(TimeSpan.FromMilliseconds(50)))
                {
                    rig.Time.Advance(TimeSpan.FromSeconds(5));
                }
            }

            Exception error = await Assert.ThrowsAsync<Exception>(() => refresh);
            Assert.AreEqual(testCase.GetProperty("fatal").GetBoolean(), TokenRefresher.IsFatal(error), name);
        }
    }
}
