using System.Net;
using TsubasaDesk.Core.Engine;

namespace TsubasaDesk.Tests;

public sealed class EngineControlChannelTests
{
    [Fact]
    public void Unix_socket_is_named_beside_the_generated_configuration()
    {
        using var dir = new TemporaryDirectory("control-socket-path");
        var configPath = Path.Combine(dir.Path, "yamabiko.toml");

        Assert.Equal(Path.Combine(dir.Path, "yamabiko.sock"),
            EngineControlChannel.SocketPathForConfig(configPath));
    }

    [Fact]
    public async Task Quit_posts_to_the_unix_socket_control_endpoint()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK);
        string? connectedTo = null;

        var quit = await EngineControlChannel.TryQuitViaSocketAsync(
            @"C:\runtime\yamabiko.sock",
            path => { connectedTo = path; return new HttpMessageInvoker(handler); });

        Assert.True(quit);
        Assert.Equal(@"C:\runtime\yamabiko.sock", connectedTo);
        Assert.Equal(HttpMethod.Post, handler.Request?.Method);
        Assert.Equal("http://localhost/quit", handler.Request?.RequestUri?.ToString());
    }

    [Fact]
    public async Task An_unavailable_or_refusing_socket_leaves_tcp_quit_as_the_fallback()
    {
        using var dir = new TemporaryDirectory("control-socket-missing");

        var missing = await EngineControlChannel.TryQuitViaSocketAsync(Path.Combine(dir.Path, "missing.sock"));
        Assert.False(missing);

        var refusing = await EngineControlChannel.TryQuitViaSocketAsync(
            Path.Combine(dir.Path, "refusing.sock"),
            _ => new HttpMessageInvoker(new RecordingHandler(HttpStatusCode.Forbidden)));
        Assert.False(refusing);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _statusCode;

        public RecordingHandler(HttpStatusCode statusCode) => _statusCode = statusCode;

        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(_statusCode));
        }
    }
}
