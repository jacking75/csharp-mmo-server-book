using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharedProtocol;

namespace GatewayServer.Field;

// 링크 하나의 송수신 상태와, 링크 작업을 멈추는 손잡이.
public sealed partial class FieldGameConnectionManager
{
    /// <summary>링크 작업 하나와 그것을 멈추는 손잡이.</summary>
    private sealed class LinkWorker(FieldRouteOptions route, CancellationToken hostToken)
    {
        private readonly CancellationTokenSource _cancellation = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        private Task _task = Task.CompletedTask;
        public FieldRouteOptions Route { get; } = route;

        public void Start(Func<FieldRouteOptions, CancellationToken, Task> run) => _task = run(Route, _cancellation.Token);

        public async Task StopAsync()
        {
            await _cancellation.CancelAsync();
            try
            {
                await _task;
            }
            catch (OperationCanceledException) { }

            _cancellation.Dispose();
        }
    }

    // pong이 얼마나 오래 안 왔는지를 재므로 단조 증가 눈금을 쓴다.
    private sealed class Link(Stream stream, TimeProvider time)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly TimeProvider _time = time;
        // 링크마다 하나씩 두고 계속 되쓴다. 송신은 자물쇠가, 수신은 루프 하나가 순서를 보장한다.
        private readonly PacketFrameBuffer _send = new();
        private long _pingSequence;
        private int _sendWaiters;
        private long _lastPongTimestamp = time.GetTimestamp();
        public PacketFrameBuffer Receive { get; } = new();
        public Stream Stream { get; } = stream;
        public TimeSpan PongAge => _time.GetElapsedTime(Interlocked.Read(ref _lastPongTimestamp));
        /// <summary>송신 잠금을 기다리는 호출 수. 잠금은 상한 없는 대기열이라 이 값이 유일한 깊이 계기다.</summary>
        public int SendWaiters => Volatile.Read(ref _sendWaiters);
        public long NextPing() => Interlocked.Increment(ref _pingSequence);

        public void ConfirmPong(long sequence)
        {
            if (sequence <= Volatile.Read(ref _pingSequence))
            {
                Interlocked.Exchange(ref _lastPongTimestamp, _time.GetTimestamp());
            }
        }

        public async Task<bool> SendAsync<T>(T message, InternalFieldPacketId id, CancellationToken token) where T : PacketBase
        {
            // 직렬화를 자물쇠 안에서 한다. 버퍼가 하나뿐이라 만드는 동안 남이 끼어들면 안 된다.
            Interlocked.Increment(ref _sendWaiters);
            try
            {
                await _sendLock.WaitAsync(token);
            }
            finally
            {
                Interlocked.Decrement(ref _sendWaiters);
            }

            try
            {
                await Stream.WriteAsync(_send.Write(message, (ushort)id), token);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            finally
            {
                _sendLock.Release();
            }
        }
    }
}
