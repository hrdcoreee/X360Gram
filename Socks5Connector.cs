using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace X360Gram;

static class Socks5Connector
{
    const int ConnectTimeoutMs = 10000;

    public static async Task<TcpClient> ConnectDirectAsync(
        string targetHost,
        int targetPort,
        CancellationToken ct = default)
    {
        var tcp = new TcpClient();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(ConnectTimeoutMs);
            await tcp.ConnectAsync(targetHost, targetPort, timeoutCts.Token).ConfigureAwait(false);
            return tcp;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    public static async Task<TcpClient> ConnectAsync(
        Uri proxyUri,
        string? username,
        string? password,
        string targetHost,
        int targetPort,
        CancellationToken ct = default)
    {
        var tcp = new TcpClient();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(ConnectTimeoutMs);
            CancellationToken token = timeoutCts.Token;

            await tcp.ConnectAsync(proxyUri.Host, proxyUri.Port, token).ConfigureAwait(false);
            NetworkStream stream = tcp.GetStream();

            bool hasAuth = !string.IsNullOrEmpty(username);
            byte[] greeting = hasAuth
                ? new byte[] { 0x05, 0x02, 0x00, 0x02 }
                : new byte[] { 0x05, 0x01, 0x00 };

            await stream.WriteAsync(greeting, token).ConfigureAwait(false);
            byte[] choice = await ReadExactAsync(stream, 2, token).ConfigureAwait(false);
            if (choice[0] != 0x05)
                throw new IOException("SOCKS5: invalid server version.");

            if (choice[1] == 0x02)
            {
                if (!hasAuth)
                    throw new IOException("SOCKS5: proxy requires authentication.");

                byte[] userBytes = Encoding.UTF8.GetBytes(username!);
                byte[] passBytes = Encoding.UTF8.GetBytes(password ?? "");
                var auth = new byte[3 + userBytes.Length + passBytes.Length];
                auth[0] = 0x01;
                auth[1] = (byte)userBytes.Length;
                Buffer.BlockCopy(userBytes, 0, auth, 2, userBytes.Length);
                auth[2 + userBytes.Length] = (byte)passBytes.Length;
                Buffer.BlockCopy(passBytes, 0, auth, 3 + userBytes.Length, passBytes.Length);

                await stream.WriteAsync(auth, token).ConfigureAwait(false);
                byte[] authReply = await ReadExactAsync(stream, 2, token).ConfigureAwait(false);
                if (authReply[1] != 0x00)
                    throw new IOException("SOCKS5: authentication failed.");
            }
            else if (choice[1] != 0x00)
            {
                throw new IOException($"SOCKS5: unsupported auth method 0x{choice[1]:X2}.");
            }

            byte[] addrPayload;
            if (IPAddress.TryParse(targetHost, out IPAddress? ip))
            {
                byte[] ipBytes = ip.GetAddressBytes();
                if (ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    addrPayload = new byte[1 + 4];
                    addrPayload[0] = 0x01;
                    Buffer.BlockCopy(ipBytes, 0, addrPayload, 1, 4);
                }
                else
                {
                    addrPayload = new byte[1 + 16];
                    addrPayload[0] = 0x04;
                    Buffer.BlockCopy(ipBytes, 0, addrPayload, 1, 16);
                }
            }
            else
            {
                byte[] hostBytes = Encoding.ASCII.GetBytes(targetHost);
                addrPayload = new byte[2 + hostBytes.Length];
                addrPayload[0] = 0x03;
                addrPayload[1] = (byte)hostBytes.Length;
                Buffer.BlockCopy(hostBytes, 0, addrPayload, 2, hostBytes.Length);
            }

            var request = new byte[3 + addrPayload.Length + 2];
            request[0] = 0x05;
            request[1] = 0x01; // CONNECT
            request[2] = 0x00;
            Buffer.BlockCopy(addrPayload, 0, request, 3, addrPayload.Length);
            request[^2] = (byte)(targetPort >> 8);
            request[^1] = (byte)(targetPort & 0xFF);

            await stream.WriteAsync(request, token).ConfigureAwait(false);
            byte[] replyHead = await ReadExactAsync(stream, 4, token).ConfigureAwait(false);
            if (replyHead[0] != 0x05 || replyHead[1] != 0x00)
                throw new IOException($"SOCKS5: connect failed (code 0x{replyHead[1]:X2}).");

            int skip = replyHead[3] switch
            {
                0x01 => 4 + 2,
                0x04 => 16 + 2,
                0x03 => (await ReadExactAsync(stream, 1, token).ConfigureAwait(false))[0] + 2,
                _ => throw new IOException($"SOCKS5: unknown ATYP 0x{replyHead[3]:X2}."),
            };
            _ = await ReadExactAsync(stream, skip, token).ConfigureAwait(false);

            return tcp;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        int readTotal = 0;
        while (readTotal < count)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(readTotal, count - readTotal), ct).ConfigureAwait(false);
            if (n <= 0)
                throw new EndOfStreamException("SOCKS5: unexpected end of stream.");
            readTotal += n;
        }
        return buffer;
    }
}
