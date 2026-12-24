using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ImagineVR
{
    /// <summary>What the service answered: with 0 for a status it didn't, or what it said made no sense.</summary>
    public readonly struct ServiceAnswer
    {
        public readonly int Status;
        public readonly Dictionary<string, object> Said;
        public readonly IReadOnlyList<object> Items;

        public ServiceAnswer(int status, Dictionary<string, object> said, List<object> items = null)
        {
            Status = status;
            Said = said ?? new Dictionary<string, object>();
            Items = items == null ? Array.Empty<object>() : (IReadOnlyList<object>)items;
        }

        public static readonly ServiceAnswer Lost = new ServiceAnswer(0, null);
        public bool Good => Status == 200;
        /// <summary>The sentence that came with an error, to be shown as it is.</summary>
        public string Message => Said.Text("message") ?? "The service didn't answer. Try it once more.";
        public string Code => Said.Text("code");
    }

    /// <summary>What is in what the service says. Null is for what is not there, and for what is something else than was looked for.</summary>
    public static class ServiceWords
    {
        public static object Get(this Dictionary<string, object> of, string name) => of != null && of.TryGetValue(name, out object v) ? v : null;
        public static string Text(this Dictionary<string, object> of, string name) => of.Get(name) as string;
        public static double? Number(this Dictionary<string, object> of, string name) => of.Get(name) as double?;
        public static bool Yes(this Dictionary<string, object> of, string name) => of.Get(name) is true;
        public static Dictionary<string, object> Under(this Dictionary<string, object> of, string name) => of.Get(name) as Dictionary<string, object>;
        public static IEnumerable<Dictionary<string, object>> Each(this Dictionary<string, object> of, string name) =>
            of.Get(name) is List<object> all ? all.OfType<Dictionary<string, object>>() : Enumerable.Empty<Dictionary<string, object>>();
    }

    /// <summary>The app's own way to ask the service (docs/desktop-service.md, "Asking it").</summary>
    public interface IServiceDoor
    {
        /// <summary>Asks, with `body` or with nothing to say (then it is a GET, or a POST if `post`). `then` is called once, whatever comes of it, and on any thread.</summary>
        void Ask(string path, bool post, string body, float seconds, Action<ServiceAnswer> then);
        /// <summary>Nobody asks any more. What is still under way is answered with nothing.</summary>
        void Shut();
    }

    /// <summary>
    /// By HTTP on this computer, by no proxy: the secret and the key go this way. Whatever goes
    /// wrong is told as no answer, and what was asked is not in what is told, nor in any log.
    /// </summary>
    public sealed class ServiceDoor : IServiceDoor
    {
        readonly HttpClient _client;
        readonly CancellationTokenSource _shut = new CancellationTokenSource();

        public ServiceDoor(int port, string secret)
        {
            _client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = Timeout.InfiniteTimeSpan };
            _client.DefaultRequestHeaders.Add("X-App-Token", secret);
            _client.DefaultRequestHeaders.ExpectContinue = false;
        }

        public void Ask(string path, bool post, string body, float seconds, Action<ServiceAnswer> then)
        {
            Task.Run(async () =>
            {
                ServiceAnswer answer = ServiceAnswer.Lost;
                try
                {
                    using (var until = CancellationTokenSource.CreateLinkedTokenSource(_shut.Token))
                    using (var request = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, path))
                    {
                        until.CancelAfter(TimeSpan.FromSeconds(seconds));
                        if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                        using (HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, until.Token).ConfigureAwait(false))
                        {
                            object responseBody = MiniJson.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                            if (responseBody is Dictionary<string, object> said) answer = new ServiceAnswer((int)response.StatusCode, said);
                            else if (responseBody is List<object> items) answer = new ServiceAnswer((int)response.StatusCode, null, items);
                        }
                    }
                }
                catch (Exception) { /* no answer, and that is all there is to tell of it */ }
                then(answer);
            });
        }

        public void Shut() { _shut.Cancel(); }
    }
}
