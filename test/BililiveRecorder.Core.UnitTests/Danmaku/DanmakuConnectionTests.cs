using System;
using System.Threading;
using System.Threading.Tasks;
using BililiveRecorder.Core.Api;
using BililiveRecorder.Core.Api.Danmaku;
using BililiveRecorder.Core.Api.Model;
using BililiveRecorder.Core.Config;
using BililiveRecorder.Core.Config.V3;
using BililiveRecorder.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Xunit;

namespace BililiveRecorder.Core.UnitTests.Danmaku
{
    public class DanmakuConnectionTests
    {
        private static ServiceProvider CreateServices(ConfigV3 config, TestRoomApi api, TestDanmakuClient client) =>
            new ServiceCollection()
                .AddFlv()
                .AddRecorderConfig(config)
                .AddRecorder()
                .AddSingleton(Log.Logger)
                .AddSingleton<IApiClient>(api)
                .AddSingleton<IDanmakuClient>(client)
                .BuildServiceProvider();

        [Fact]
        public async Task PollingStartsRecordingWithDanmakuDisabledAsync()
        {
            var config = new ConfigV3 { DisableConfigSave = true };
            config.Global.EnableDanmakuConnection = false;
            config.Global.TimingCheckInterval = 1;
            using var api = new TestRoomApi { Live = false };
            using var client = new TestDanmakuClient();
            using var services = CreateServices(config, api, client);
            var room = services.GetRequiredService<IRecorder>().AddRoom(1);

            Assert.True(await api.RoomChecks.WaitAsync(5000));
            api.Live = true;
            Assert.True(await api.StreamRequests.WaitAsync(5000));
            Assert.True(room.Streaming);
            Assert.Equal(0, client.Connections.CurrentCount);
        }

        [Fact]
        public async Task ToggleKeepsRoomRefreshAndStopsReconnectsAsync()
        {
            var config = new ConfigV3 { DisableConfigSave = true };
            config.Global.EnableDanmakuConnection = false;
            config.Global.TimingDanmakuRetry = 10;
            using var client = new TestDanmakuClient();
            using var api = new TestRoomApi();
            using var services = CreateServices(config, api, client);
            var room = services.GetRequiredService<IRecorder>().AddRoom(1, false);

            await room.RefreshRoomInfoAsync();
            Assert.True(room.Streaming);
            Assert.False(await client.Connections.WaitAsync(100));

            config.Global.EnableDanmakuConnection = true;
            Assert.True(await client.Connections.WaitAsync(3000));
            Assert.True(room.DanmakuConnected);

            config.Global.EnableDanmakuConnection = false;
            Assert.False(room.DanmakuConnected);
            await room.RefreshRoomInfoAsync();
            Assert.False(await client.Connections.WaitAsync(100));
            Assert.True(room.Streaming);

            config.Global.EnableDanmakuConnection = true;
            Assert.True(await client.Connections.WaitAsync(3000));
            await client.DisconnectAsync();
            config.Global.EnableDanmakuConnection = false;
            Assert.False(await client.Connections.WaitAsync(100));
        }

        private sealed class TestRoomApi : IApiClient
        {
            public bool Live { get; set; } = true;
            public SemaphoreSlim RoomChecks { get; } = new SemaphoreSlim(0);
            public SemaphoreSlim StreamRequests { get; } = new SemaphoreSlim(0);

            public Task<BilibiliApiResponse<RoomInfo>> GetRoomInfoAsync(int roomid)
            {
                var status = this.Live ? 1 : 0;
                this.RoomChecks.Release();
                return Task.FromResult(new BilibiliApiResponse<RoomInfo>
                {
                    Data = new RoomInfo
                    {
                        Room = new RoomInfo.InnerRoomInfo { RoomId = roomid, LiveStatus = status },
                        User = new RoomInfo.UserInfo { BaseInfo = new RoomInfo.UserBaseInfo() }
                    }
                });
            }

            public Task<BilibiliApiResponse<RoomPlayInfo>> GetStreamUrlAsync(int roomid, int qn)
            {
                this.StreamRequests.Release();
                return Task.FromResult(new BilibiliApiResponse<RoomPlayInfo>());
            }

            public void Dispose()
            {
                this.RoomChecks.Dispose();
                this.StreamRequests.Dispose();
            }
        }

        private sealed class TestDanmakuClient : IDanmakuClient
        {
            public SemaphoreSlim Connections { get; } = new SemaphoreSlim(0);
            public bool Connected { get; private set; }
            public event EventHandler<StatusChangedEventArgs>? StatusChanged;
            public event EventHandler<DanmakuReceivedEventArgs>? DanmakuReceived { add { } remove { } }
            public Func<string, string?>? BeforeHandshake { get; set; }

            public Task ConnectAsync(int roomid, DanmakuTransportMode transportMode, string? bindAddress,
                AllowedAddressFamily allowedAddressFamily, CancellationToken cancellationToken)
            {
                Connected = true;
                StatusChanged?.Invoke(this, StatusChangedEventArgs.True);
                Connections.Release();
                return Task.CompletedTask;
            }

            public Task DisconnectAsync()
            {
                Connected = false;
                StatusChanged?.Invoke(this, StatusChangedEventArgs.False);
                return Task.CompletedTask;
            }

            public void Dispose() => Connections.Dispose();
        }
    }
}
