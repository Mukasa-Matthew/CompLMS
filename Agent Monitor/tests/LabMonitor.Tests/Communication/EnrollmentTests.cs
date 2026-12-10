using System.Net;
using System.Text;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Security;
using LabMonitor.Core.Services;
using LabMonitor.Infrastructure.Communication;
using LabMonitor.Infrastructure.Security;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LabMonitor.Tests.Communication;

public class EnrollmentTests
{
    private const string Code = "K7QM-2XRP-9TWD-HC4B";
    private const string Token = "lmd_0123456789abcdefghijklmnopqrstuv";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(" k7qm-2xrp-9twd-hc4b ", "K7QM-2XRP-9TWD-HC4B")]
    [InlineData("K7QM 2XRP 9TWD HC4B", "K7QM2XRP9TWDHC4B")]
    [InlineData("short", null)]
    [InlineData("K7QM-2XRP;DROP", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Enrollment_codes_are_normalized_and_validated(string? input, string? expected)
    {
        Assert.Equal(expected, EnrollmentCode.Normalize(input));
    }

    [Theory]
    [InlineData("dev_123", "bearer", Token, true)]
    [InlineData("dev 123", "Bearer", Token, false)]
    [InlineData("dev_123", "Basic", Token, false)]
    [InlineData("dev_123", "Bearer", "too-short", false)]
    [InlineData("dev_123", "Bearer", "lmd_0123456789abcdef\r\nX-Injected: 1", false)]
    [InlineData(null, "Bearer", Token, false)]
    public void Enrollment_responses_are_validated(string? deviceId, string scheme, string credential, bool valid)
    {
        var result = EnrollmentResponseValidator.Validate(new EnrollmentResponse { DeviceId = deviceId, CredentialScheme = scheme, Credential = credential });

        Assert.Equal(valid, result is not null);
        if (valid)
        {
            Assert.Equal("Bearer", result!.CredentialScheme);
        }
    }

    [Fact]
    public void Enrollment_payloads_never_print_secrets()
    {
        var request = new EnrollmentRequest { EnrollmentCode = Code, InstallationId = Guid.NewGuid(), Hostname = "PC", AgentVersion = "0.1.0" };
        var response = new EnrollmentResponse { DeviceId = "dev_1", CredentialScheme = "Bearer", Credential = Token };

        Assert.DoesNotContain(Code, request.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, response.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Http_enrollment_posts_without_credential_and_parses_response()
    {
        var handler = FakeHttpHandler.Returning(() => Json(HttpStatusCode.OK, $"{{\"deviceId\":\"dev_42\",\"credentialScheme\":\"Bearer\",\"credential\":\"{Token}\"}}"));
        var client = CreateHttpClient(handler, new StaticCredentialStore(new DeviceCredential("Bearer", "old-credential-value")));

        var result = await client.EnrollAsync(Request(), Ct);

        Assert.True(result.Result.IsSuccess);
        Assert.Equal("dev_42", result.Response!.DeviceId);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://server.example/api/v1/agents/enroll", request.Uri.ToString());
        Assert.False(request.Headers.ContainsKey("Authorization"));
        Assert.Contains(Code, request.DecodedBody(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"deviceId\":\"dev_42\"}")]
    [InlineData("{not json")]
    [InlineData("")]
    public async Task Http_enrollment_with_unusable_body_is_transient(string body)
    {
        var handler = FakeHttpHandler.Returning(() => Json(HttpStatusCode.OK, body));

        var result = await CreateHttpClient(handler, new InMemoryDeviceCredentialStore()).EnrollAsync(Request(), Ct);

        Assert.Equal(ApiOutcome.TransientFailure, result.Result.Outcome);
        Assert.Null(result.Response);
    }

    [Fact]
    public async Task Device_enrolls_once_then_sends_with_its_credential()
    {
        var env = new Env(code: Code);
        env.Enrollment.Next = Success("dev_7");

        Assert.Null(await env.Service.EnsureEnrolledAsync(Ct));
        Assert.Null(await env.Service.EnsureEnrolledAsync(Ct));

        Assert.Equal(1, env.Enrollment.Calls);
        Assert.Equal(new DeviceCredential("Bearer", Token), await env.Store.GetAsync(Ct));
        Assert.Equal("dev_7", env.Identity.Current.DeviceId);
        Assert.Equal(Code, env.Enrollment.LastRequest!.EnrollmentCode);
        Assert.Equal(env.Identity.Current.InstallationId, env.Enrollment.LastRequest.InstallationId);
    }

    [Fact]
    public async Task Without_enrollment_code_requests_are_sent_unauthenticated()
    {
        var env = new Env(code: null);

        Assert.Null(await env.Service.EnsureEnrolledAsync(Ct));
        Assert.Equal(0, env.Enrollment.Calls);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(400)]
    public async Task Refused_enrollment_keeps_data_and_backs_off(int status)
    {
        var env = new Env(code: Code);
        var classified = ApiResultClassifier.Classify((HttpStatusCode)status);
        env.Enrollment.Next = new EnrollmentResult(new ApiResult(classified, status, Detail: "HTTP"));

        var result = await env.Service.EnsureEnrolledAsync(Ct);

        Assert.Equal(ApiOutcome.AuthenticationFailure, result!.Outcome);
        Assert.True(result.ShouldRetry);
        Assert.Contains("enrollment code", result.Detail, StringComparison.Ordinal);
        Assert.Null(await env.Store.GetAsync(Ct));
    }

    [Fact]
    public async Task Unreachable_server_during_enrollment_is_transient()
    {
        var env = new Env(code: Code);
        env.Enrollment.Next = new EnrollmentResult(ApiResult.Transient("Connection failed"));

        var result = await env.Service.EnsureEnrolledAsync(Ct);

        Assert.Equal(ApiOutcome.TransientFailure, result!.Outcome);
    }

    [Fact]
    public async Task Unknown_credential_is_discarded_and_device_enrolls_again()
    {
        var env = new Env(code: Code);
        env.Enrollment.Next = Success("dev_1");
        var inner = new FakeApiClient();
        var client = new EnrollingApiClient(inner, env.Service, env.Store);

        inner.NextResult = _ => new ApiResult(ApiOutcome.AuthenticationFailure, 401, Detail: "HTTP 401");
        var first = await client.SendHeartbeatAsync(HttpAgentApiClientTests.Heartbeat(), Ct);

        Assert.Equal(ApiOutcome.AuthenticationFailure, first.Outcome);
        Assert.Null(await env.Store.GetAsync(Ct));
        Assert.Null(env.Identity.Current.DeviceId);

        env.Enrollment.Next = Success("dev_2");
        inner.Online();
        var second = await client.SendHeartbeatAsync(HttpAgentApiClientTests.Heartbeat(), Ct);

        Assert.True(second.IsSuccess);
        Assert.Equal(2, env.Enrollment.Calls);
        Assert.Equal("dev_2", env.Identity.Current.DeviceId);
    }

    [Fact]
    public async Task Blocked_device_keeps_its_credential()
    {
        var env = new Env(code: Code);
        env.Enrollment.Next = Success("dev_1");
        var inner = new FakeApiClient();
        inner.NextResult = _ => new ApiResult(ApiOutcome.AuthenticationFailure, 403, Detail: "HTTP 403");

        var result = await new EnrollingApiClient(inner, env.Service, env.Store).SendHeartbeatAsync(HttpAgentApiClientTests.Heartbeat(), Ct);

        Assert.Equal(403, result.StatusCode);
        Assert.NotNull(await env.Store.GetAsync(Ct));
        Assert.Equal("dev_1", env.Identity.Current.DeviceId);
    }

    [Fact]
    public async Task Stale_rejection_does_not_discard_a_newer_credential()
    {
        var env = new Env(code: Code);
        await env.Store.SaveAsync(new DeviceCredential("Bearer", "newer-credential-value"), Ct);
        await env.Identity.SetDeviceIdAsync("dev_9", Ct);

        await env.Service.HandleAuthenticationFailureAsync(
            new ApiResult(ApiOutcome.AuthenticationFailure, 401), new DeviceCredential("Bearer", "older-credential-value"), Ct);

        Assert.NotNull(await env.Store.GetAsync(Ct));
        Assert.Equal("dev_9", env.Identity.Current.DeviceId);
    }

    [Fact]
    public async Task Cloned_identity_without_device_id_enrolls_again()
    {
        var env = new Env(code: Code);
        await env.Store.SaveAsync(new DeviceCredential("Bearer", "credential-of-the-master-image"), Ct);
        env.Enrollment.Next = Success("dev_clone");

        Assert.Null(await env.Service.EnsureEnrolledAsync(Ct));

        Assert.Equal(1, env.Enrollment.Calls);
        Assert.Equal(Token, (await env.Store.GetAsync(Ct))!.Token);
    }

    private static EnrollmentResult Success(string deviceId) =>
        new(ApiResult.Success(200), new EnrollmentResponse { DeviceId = deviceId, CredentialScheme = "Bearer", Credential = Token });

    private static EnrollmentRequest Request() => new()
    {
        EnrollmentCode = Code,
        InstallationId = Guid.NewGuid(),
        Hostname = "LAB1-PC-017",
        AgentVersion = "0.1.0",
    };

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpAgentApiClient CreateHttpClient(FakeHttpHandler handler, IDeviceCredentialProvider credentials) =>
        new(
            new FakeHttpClientFactory(handler),
            Options.Create(new AgentOptions { ServerUrl = "https://server.example/" }),
            credentials,
            HttpAgentApiClientTests.Runtime,
            TimeProvider.System,
            NullLogger<HttpAgentApiClient>.Instance);

    private sealed class Env
    {
        public Env(string? code)
        {
            var codes = new EnvironmentEnrollmentCodeStore();
            if (code is null)
            {
                codes.DeleteAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            else
            {
                codes.SaveAsync(code, CancellationToken.None).GetAwaiter().GetResult();
            }

            Service = new DeviceEnrollmentService(Store, codes, Enrollment, Identity, HttpAgentApiClientTests.Runtime, NullLogger<DeviceEnrollmentService>.Instance);
        }

        public InMemoryDeviceCredentialStore Store { get; } = new();

        public FakeEnrollmentClient Enrollment { get; } = new();

        public TestIdentity Identity { get; } = new();

        public DeviceEnrollmentService Service { get; }
    }

    private sealed class FakeEnrollmentClient : IEnrollmentClient
    {
        public EnrollmentResult Next { get; set; } = new(ApiResult.Transient("not set"));

        public int Calls { get; private set; }

        public EnrollmentRequest? LastRequest { get; private set; }

        public Task<EnrollmentResult> EnrollAsync(EnrollmentRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(Next);
        }
    }

    private sealed class TestIdentity : IAgentIdentityProvider
    {
        public AgentIdentity Current { get; private set; } = new() { InstallationId = Guid.NewGuid(), CreatedAtUtc = DateTimeOffset.UtcNow };

        public Task<AgentIdentity> InitializeAsync(CancellationToken cancellationToken) => Task.FromResult(Current);

        public Task<AgentIdentity> SetDeviceIdAsync(string? deviceId, CancellationToken cancellationToken) =>
            Task.FromResult(Current = Current with { DeviceId = deviceId });
    }

    private sealed class StaticCredentialStore(DeviceCredential credential) : IDeviceCredentialProvider
    {
        public Task<DeviceCredential?> GetAsync(CancellationToken cancellationToken) => Task.FromResult<DeviceCredential?>(credential);
    }
}
