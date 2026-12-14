using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Sf6Prototype;

internal static class UpdateDownload
{
    private const int BlockSize = 1024 * 1024;

    internal static async Task CopyAsync(HttpClient client, string[] routes, Func<string, Uri> url,
        long size, string path, Action<int> progress, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
        var connections = routes.ToDictionary(p => p, p => new Connection(client, url(p), size));
        var preferFirst = routes[0] == "";
        var previous = -1;
        try
        {
            while (output.Position < size)
            {
                var offset = output.Position;
                var (winner, block) = await UpdateRace.SelectAsync(routes, preferFirst,
                    (prefix, ct) => connections[prefix].ReadAsync(offset, ct), token).ConfigureAwait(false);
                foreach (var (prefix, connection) in connections)
                    if (prefix != winner) connection.Dispose();
                // Only the winning stream advances the file. Keep that stream open
                // and resume from this exact boundary if it subsequently stalls.
                if (winner != routes[0]) routes = [winner, .. routes.Where(p => p != winner)];
                preferFirst = true;
                await output.WriteAsync(block, token).ConfigureAwait(false);
                var percent = (int)(output.Position * 100 / size);
                if (percent != previous) { progress(percent); previous = percent; }
            }
        }
        finally
        {
            foreach (var connection in connections.Values) connection.Dispose();
        }
    }

    private sealed class Connection(HttpClient client, Uri url, long size) : IDisposable
    {
        private HttpResponseMessage? _response;
        private Stream? _stream;
        private byte[]? _buffer;

        public async Task<ReadOnlyMemory<byte>> ReadAsync(long offset, CancellationToken token)
        {
            _buffer ??= new byte[Math.Min(BlockSize, size)];
            if (_stream == null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
                _response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                _response.EnsureSuccessStatusCode();
                var headers = _response.Content.Headers;
                var partial = _response.StatusCode == HttpStatusCode.PartialContent;
                if (partial && (headers.ContentRange is not { Unit: "bytes" } range || range.From != offset ||
                    range.To != size - 1 || range.Length != size))
                    throw new InvalidDataException("Invalid update byte range.");
                if (headers.ContentLength is long length && length != (partial ? size - offset : size))
                    throw new InvalidDataException("Unexpected update size.");
                _stream = await _response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                // A mirror may ignore Range and return the whole package.
                for (var skip = partial ? 0 : offset; skip > 0;)
                {
                    var bytes = (int)Math.Min(skip, _buffer.Length);
                    await _stream.ReadExactlyAsync(_buffer.AsMemory(0, bytes), token).ConfigureAwait(false);
                    skip -= bytes;
                }
            }
            var block = _buffer.AsMemory(0, (int)Math.Min(size - offset, BlockSize));
            await _stream.ReadExactlyAsync(block, token).ConfigureAwait(false);
            if (offset + block.Length == size && await _stream.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0)
                throw new InvalidDataException("Update exceeds its declared size.");
            return block;
        }

        public void Dispose()
        {
            _response?.Dispose();
            _response = null;
            _stream = null;
        }
    }
}
