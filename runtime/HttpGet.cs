#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ILBackport;

// GET-only adapter. Use the framework web stack for request framing,
// redirects, proxies and certificate validation. Do not override TLS policy.
namespace System.Net.Http
{
    public enum HttpCompletionOption { ResponseContentRead, ResponseHeadersRead }

    public class HttpRequestException : Exception
    {
        public HttpRequestException(string message) : base(message) { }
        public HttpRequestException(string message, Exception inner) : base(message, inner) { }
    }

    public class HttpClient : IDisposable
    {
        readonly CancellationTokenSource closing = new CancellationTokenSource();
        readonly object gate = new object();
        bool disposed;

        public Task<HttpResponseMessage> GetAsync(Uri uri, HttpCompletionOption mode, CancellationToken token)
        {
            if (uri == null) throw new ArgumentNullException(nameof(uri));
            if (!uri.IsAbsoluteUri || uri.Scheme != "http" && uri.Scheme != "https")
                throw new ArgumentException("Expected an absolute HTTP or HTTPS URI.");
            if (mode != HttpCompletionOption.ResponseContentRead && mode != HttpCompletionOption.ResponseHeadersRead)
                throw new ArgumentOutOfRangeException(nameof(mode));
            CancellationToken lifetime;
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException(nameof(HttpClient));
                lifetime = closing.Token;
            }
            return Library.QueueIO(token, () =>
            {
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.CookieContainer = cookies;
                using (token.Register(request.Abort))
                using (lifetime.Register(request.Abort))
                {
                    HttpWebResponse response = null;
                    try
                    {
                        try
                        {
#if WP7
                            // The phone has only the asynchronous request API.
                            // QueueIO runs here on a worker, outside the UI loop.
                            var pending = request.BeginGetResponse(null, null);
                            response = (HttpWebResponse)request.EndGetResponse(pending);
#else
                            response = (HttpWebResponse)request.GetResponse();
#endif
                        }
                        catch (WebException e) when (e.Response is HttpWebResponse) { response = (HttpWebResponse)e.Response; }
                        var result = new HttpResponseMessage(response, mode == HttpCompletionOption.ResponseContentRead);
                        token.ThrowIfCancellationRequested();
                        lifetime.ThrowIfCancellationRequested();
                        return result;
                    }
                    catch (Exception e)
                    {
                        response?.Close();
                        token.ThrowIfCancellationRequested();
                        lifetime.ThrowIfCancellationRequested();
                        if (e is WebException || e is IOException) throw new HttpRequestException(e.Message, e);
                        throw;
                    }
                }
            });
        }
        readonly CookieContainer cookies = new CookieContainer();

        public async Task<byte[]> GetByteArrayAsync(Uri uri, CancellationToken token)
        {
            using (var message = await GetAsync(uri, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                message.EnsureSuccessStatusCode();
                return message.Content.Bytes();
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
            }
            closing.Cancel();
        }
    }

    public class HttpResponseMessage : IDisposable
    {
        public HttpContent Content { get; }
        public HttpStatusCode StatusCode { get; }
        public bool IsSuccessStatusCode => (int)StatusCode >= 200 && (int)StatusCode < 300;
        internal HttpResponseMessage(HttpWebResponse response, bool buffer)
        {
            StatusCode = response.StatusCode;
            Content = new HttpContent(response, buffer);
        }
        public HttpResponseMessage EnsureSuccessStatusCode()
        {
            if (!IsSuccessStatusCode) throw new HttpRequestException("HTTP status " + (int)StatusCode);
            return this;
        }
        public void Dispose() => Content.Dispose();
    }

    public class HttpContent : IDisposable
    {
        readonly HttpWebResponse response;
        readonly Stream stream;
        bool disposed;
        internal HttpContent(HttpWebResponse response, bool buffer)
        {
            this.response = response;
            var source = response.GetResponseStream();
            if (buffer)
            {
                var data = new MemoryStream();
                using (source) Library.CopyTo(source, data);
                data.Position = 0;
                stream = data;
            }
            else stream = new Body(source);
        }
        internal byte[] Bytes() => ((MemoryStream)stream).ToArray();
        public Task<Stream> ReadAsStreamAsync(CancellationToken token)
        {
            if (disposed) throw new ObjectDisposedException(nameof(HttpContent));
            return token.IsCancellationRequested ? Task.FromCanceled<Stream>(token) : Task.FromResult(stream);
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { stream.Dispose(); }
            finally { response.Close(); }
        }

        sealed class Body(Stream source) : Stream, IStreamRead
        {
            public override bool CanRead => source.CanRead;
            public override bool CanWrite => false;
            public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] b, int offset, int count) => throw new NotSupportedException();
            public override int Read(byte[] b, int offset, int count) => source.Read(b, offset, count);
            public Task<int> ReadAsync(byte[] b, int offset, int count, CancellationToken token) =>
                Library.QueueIO(token, () =>
                {
                    using (token.Register(source.Close))
                    {
                        try { return source.Read(b, offset, count); }
                        finally { token.ThrowIfCancellationRequested(); }
                    }
                });
            protected override void Dispose(bool disposing)
            {
                if (disposing) source.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
#endif
