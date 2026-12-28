using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using static SidsPS5.Core.Lang;

namespace SidsPS5.Core
{
    /// <summary>Pedidos HTTP simples e síncronos (correm sempre fora da thread da interface).</summary>
    static class Http
    {
        const string UserAgent = "sidsPS5";
        const int MaxTextBytes = 16 * 1024 * 1024;

        public static string GetText(string url, string accept = "*/*", string token = null, int timeout = 10000, bool allowRedirect = true)
        {
            var request = Create(url, "GET", timeout);
            request.AllowAutoRedirect = allowRedirect;
            request.Accept = accept;
            if (!string.IsNullOrEmpty(token)) request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            return ReadText(request);
        }

        public static string PostJson(string url, string body, int timeout)
        {
            var request = Create(url, "POST", timeout);
            request.Accept = request.ContentType = "application/json";
            var bytes = Encoding.UTF8.GetBytes(body);
            using (var stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
            return ReadText(request);
        }

        /// <summary>Nome e tamanho de um ficheiro sem o descarregar; null quando o servidor não os indica.</summary>
        public static void Head(string url, out string fileName, out long? size)
        {
            fileName = null;
            size = null;
            try
            {
                using (var response = Open(Create(url, "HEAD", 15000)))
                {
                    if (response.ContentLength > 0) size = response.ContentLength;
                    var disposition = response.Headers["Content-Disposition"];
                    var match = System.Text.RegularExpressions.Regex.Match(disposition ?? "", "filename\\*?=(?:UTF-8'')?\"?([^\";]+)");
                    if (match.Success) fileName = Uri.UnescapeDataString(match.Groups[1].Value.Trim());
                }
            }
            catch (Exception e) when (IsNetworkError(e)) { }
        }

        /// <summary>Descarrega para um ficheiro temporário e só o troca pelo definitivo quando está completo.</summary>
        public static void Download(string url, string destination, Action<long, long> progress)
        {
            var temp = destination + ".part";
            try
            {
                using (var output = Streams.CreateLocal(temp))
                    DownloadTo(url, output, progress);
                File.Delete(destination);
                File.Move(temp, destination);
            }
            finally { File.Delete(temp); }
        }

        public static void DownloadTo(string url, Stream output, Action<long, long> progress)
        {
            using (var response = Open(Create(url, "GET", 30000)))
            using (var input = response.GetResponseStream())
            {
                // Uma página em vez do ficheiro (aviso do site, portal do Wi-Fi) nunca pode seguir para a consola.
                if (response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
                    throw new IOException(T("o servidor enviou uma página em vez do ficheiro"));
                var expected = response.ContentLength;
                var total = Streams.Copy(input, output, done => progress?.Invoke(done, expected));
                if (total == 0 || expected > 0 && total != expected)
                    throw new IOException(T("transferência incompleta ({0} de {1} bytes)", total, expected));
            }
        }

        /// <summary>InvalidDataException: o servidor anunciou uma resposta comprimida que não o era.</summary>
        public static bool IsNetworkError(Exception e) =>
            e is WebException || e is SocketException || e is InvalidDataException || e is IOException && !Streams.IsLocalError(e);

        /// <summary>Explicação curta de uma falha de rede, no idioma da app.</summary>
        public static string Explain(Exception e)
        {
            if (e is WebException web)
                switch (web.Status)
                {
                    case WebExceptionStatus.Timeout:
                    case WebExceptionStatus.RequestCanceled: return T("o servidor não respondeu a tempo");
                    case WebExceptionStatus.NameResolutionFailure: return T("sem ligação à Internet");
                    case WebExceptionStatus.ConnectFailure: return T("não foi possível ligar ao servidor");
                    case WebExceptionStatus.ProtocolError: return web.Message;
                    case WebExceptionStatus.TrustFailure:
                    case WebExceptionStatus.SecureChannelFailure: return T("a ligação segura foi recusada; vê se a data e a hora do PC estão certas");
                    default: return T("a ligação foi cortada");
                }
            switch ((e.GetBaseException() as SocketException)?.SocketErrorCode)
            {
                case null: return e.Message;
                case SocketError.TimedOut: return T("não houve resposta a tempo");
                case SocketError.ConnectionRefused: return T("a porta está fechada");
                case SocketError.HostNotFound: return T("o endereço não existe");
                case SocketError.HostUnreachable:
                case SocketError.NetworkUnreachable: return T("o endereço não está acessível nesta rede");
                default: return T("a ligação foi cortada");
            }
        }

        /// <summary>Envia o pedido. Um erro HTTP fica logo com a explicação na mensagem e a ligação libertada.</summary>
        static WebResponse Open(HttpWebRequest request)
        {
            try
            {
                var response = request.GetResponse();
                // Um pedido seguro nunca pode acabar em http: qualquer um na rede trocava o ficheiro.
                if (request.RequestUri.Scheme != Uri.UriSchemeHttps || response.ResponseUri.Scheme == Uri.UriSchemeHttps) return response;
                response.Close();
                throw new IOException(T("o servidor mandou para um endereço sem segurança"));
            }
            catch (WebException e) when (e.Response is HttpWebResponse response)
            {
                throw new WebException(Describe(response), e, e.Status, response);
            }
        }

        static string Describe(HttpWebResponse response)
        {
            string detail = null;
            // Ler e fechar o corpo liberta a ligação: sem isso, dois erros do mesmo servidor bloqueavam o pedido seguinte.
            try
            {
                using (var reader = new StreamReader(response.GetResponseStream()))
                    detail = Json.Text(Json.Parse(reader.ReadToEnd()), "error", "message", "detail");
            }
            catch (Exception e) when (e is FormatException || IsNetworkError(e)) { }
            var code = (int)response.StatusCode;
            detail = detail ?? (code == 429 ? T("demasiados pedidos seguidos") : code >= 500 ? T("o servidor está com problemas") : null);
            return $"HTTP {code}" + (detail == null ? "" : $": {detail}");
        }

        static HttpWebRequest Create(string url, string method, int timeout)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps)
                throw new IOException(T("o endereço não é válido"));
            var request = WebRequest.CreateHttp(address);
            request.Method = method;
            request.UserAgent = UserAgent;
            request.Timeout = request.ReadWriteTimeout = timeout;
            // Os serviços da consola não respondem a «100-continue», e o pedido ficaria à espera.
            request.ServicePoint.Expect100Continue = false;
            request.AutomaticDecompression = method == "GET" ? DecompressionMethods.GZip | DecompressionMethods.Deflate : DecompressionMethods.None;
            // A consola está na rede local: nunca passa pelo proxy do sistema.
            if (IPAddress.TryParse(request.RequestUri.Host, out _)) request.Proxy = null;
            return request;
        }

        static string ReadText(HttpWebRequest request)
        {
            // O tempo limite recomeça a cada byte recebido: sem um limite total, um servidor muito lento prendia a app.
            using (new Timer(_ => request.Abort(), null, 3 * request.Timeout, Timeout.Infinite))
            using (var response = Open(request))
            using (var input = response.GetResponseStream())
            using (var buffer = new MemoryStream())
            {
                var total = Streams.Copy(input, buffer, done => { if (done > MaxTextBytes) throw new IOException(T("resposta demasiado grande")); });
                if (total < response.ContentLength) throw new IOException(T("a resposta chegou incompleta"));
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }
    }

    static class Streams
    {
        public static FileStream OpenLocal(string path) =>
            Local(() => File.OpenRead(path), T("Não consegui abrir o ficheiro {0} no PC. Confirma que existe e que não está a ser usado por outro programa.", path));

        public static FileStream CreateLocal(string path) =>
            Local(() => File.Create(path), T("Não consegui gravar {0} no PC. Escolhe outra pasta ou liberta espaço no disco.", path));

        static FileStream Local(Func<FileStream> open, string error)
        {
            try { return open(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { throw new Ps5Exception(error, e); }
        }

        /// <summary>Disco cheio, ficheiro preso por outro programa…: foi o Windows a recusar, a ligação está boa.</summary>
        public static bool IsLocalError(Exception e) => e is UnauthorizedAccessException || e is IOException && (uint)e.HResult >> 16 == 0x8007;

        public static long Copy(Stream input, Stream output, Action<long> progress)
        {
            var buffer = new byte[128 * 1024];
            long total = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
                total += read;
                progress?.Invoke(total);
            }
            return total;
        }
    }
}
