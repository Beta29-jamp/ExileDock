using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using ExileCore.Core;

/// <summary>Exchange rates without the network: a stand-in answers for poe.ninja.</summary>
internal static class EconomyTests
{
    private sealed class FakeNinja : HttpMessageHandler
    {
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var response = new HttpResponseMessage(Status);
            if (Status == HttpStatusCode.TooManyRequests) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(120));
            var body = request.RequestUri!.Query.Contains("type=Currency")
                ? """{"items":[{"id":"exalted","name":"Exalted Orb"},{"id":"chaos","name":"Chaos Orb"},{"id":"divine","name":"Divine Orb"}],"lines":[{"id":"divine","primaryValue":1},{"id":"exalted","primaryValue":0.01},{"id":"chaos","primaryValue":0.2}]}"""
                : """{"items":[],"lines":[]}""";
            response.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return Task.FromResult(response);
        }
    }

    internal static async Task Run(Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("p2h-economy-").FullName;
        try
        {
            var empty = new CurrencySnapshot { League = "L", IsFallback = true };
            check(empty.ChaosPerDivine is null && empty.ExaltedPerDivine is null && empty.CurrencyToDivine("exalted", 100) is null &&
                  empty.DivineToChaos(2) is null && empty.CurrencyToDivine("divine", 3) == 3 && empty.Freshness(DateTimeOffset.Now) == RateFreshness.Unavailable,
                "economy: without data nothing is converted and no built-in rate stands in");

            var offline = new FakeNinja { Status = HttpStatusCode.ServiceUnavailable };
            using (var client = new NinjaClient(folder, offline))
            {
                var none = await client.GetCurrencyAsync("League");
                check(!none.HasRates && none.StatusLine(DateTimeOffset.Now) == "курсы недоступны" && none.Categories.Count == 0 &&
                      NinjaClient.TopRows(none).Count == 0, "economy: no network and no cache gives 'not available'");
            }

            var online = new FakeNinja();
            using (var client = new NinjaClient(folder, online))
            {
                var live = await client.GetCurrencyAsync("League");
                var requests = online.Requests;
                var again = await client.GetCurrencyAsync("League");
                check(live.Freshness(DateTimeOffset.Now) == RateFreshness.Live && live.ExaltedPerDivine == 100 && live.ChaosPerDivine == 5 &&
                      ReferenceEquals(live, again) && online.Requests == requests, "economy: one snapshot is shared and not fetched twice");
            }

            using (var client = new NinjaClient(folder, new FakeNinja { Status = HttpStatusCode.ServiceUnavailable }))
            {
                var cached = await client.GetCurrencyAsync("League");
                check(cached.ExaltedPerDivine == 100 && cached.Freshness(cached.Updated.AddHours(1)) == RateFreshness.Cached &&
                      cached.Freshness(cached.Updated.AddHours(25)) == RateFreshness.Stale &&
                      cached.StatusLine(cached.Updated.AddHours(25)).StartsWith("нет связи · устаревшие курсы от"),
                    "economy: the cached answer is used and labelled with its age");
                var other = await client.GetCurrencyAsync("Other league");
                check(!other.HasRates, "economy: a cache of another league is not used");
            }

            var busy = new FakeNinja { Status = HttpStatusCode.TooManyRequests };
            using (var client = new NinjaClient(folder, busy))
            {
                await client.GetCurrencyAsync("League", force: true);
                var after = busy.Requests;
                await client.GetCurrencyAsync("League", force: true);
                await client.GetCurrencyAsync("Other league", force: true);
                check(after == 1 && busy.Requests == 1, $"economy: after 429 with Retry-After nothing more is asked ({busy.Requests} request)");
            }
        }
        finally { Directory.Delete(folder, true); }
    }
}
