using System.Net;
using System.Text.Json.Nodes;
using Momoka.FnNas;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class FnNasProtocolTests
{
    private static void RegisterMore()
    {
        Test("飞牛管理剧集与人物协议：批量改号、批量删除、解除匹配与人物刷新编辑走官方路径和正文", () =>
        {
            using var transport = new FixtureTransport(request =>
            {
                CheckSignature(request);
                Assert.Equal(Secret, request.Headers["Authorization"]);
                return request.Uri.AbsolutePath switch
                {
                    "/v/api/v1/person/getEditDetail" => Reply("""{"guid":"p1","name":"演员"}"""),
                    _ => Reply("true")
                };
            });
            using var http = new FnNasHttp(transport, disposeHandler: false);
            var client = new FnNasClient(http);

            client.BatchRescrapAsync(Connection, FnNasItemActions.BatchRescrap("trim-1",
            [
                new FnNasEpisodeChange("media-1", 1, 3),
                new FnNasEpisodeChange("media-2", 2, -1)
            ])).GetAwaiter().GetResult();
            client.BatchDeleteMediaAsync(Connection, FnNasItemActions.BatchDeleteMedia(true, ["media-1", "media-2", "media-1"]))
                .GetAwaiter().GetResult();
            client.BatchDeleteMediaAsync(Connection, FnNasItemActions.BatchDeleteMedia(false, ["media-3"]))
                .GetAwaiter().GetResult();
            client.UnscrapAsync(Connection, "item-1").GetAwaiter().GetResult();
            client.UnscrapAsync(Connection, "item-1", ["media-1"]).GetAwaiter().GetResult();
            client.RefreshPersonAsync(Connection, FnNasItemActions.PersonRefresh("person-1", FnNasItemActions.RefreshAll))
                .GetAwaiter().GetResult();
            var detail = client.GetPersonEditDetailAsync(Connection, "person-1").GetAwaiter().GetResult();
            client.SavePersonEditDetailAsync(Connection, detail).GetAwaiter().GetResult();

            var sent = transport.Requests.Select(request =>
                $"{request.Method.Method} {request.Uri.AbsolutePath} {request.Body}").ToArray();
            Assert.Equal("POST /v/api/v1/scrap/rescrap/batch {\"media_items\":[{\"media_guid\":\"media-1\",\"season_number\":1,\"episode_number\":3,\"source\":\"trim_id\",\"source_id\":\"trim-1\"},{\"media_guid\":\"media-2\",\"season_number\":2,\"episode_number\":-1,\"source\":\"trim_id\",\"source_id\":\"trim-1\"}]}", sent[0]);
            Assert.Equal("DELETE /v/api/v1/item/media/batch {\"delete_file\":1,\"media_guids\":[\"media-1\",\"media-2\"]}", sent[1]);
            Assert.Equal("DELETE /v/api/v1/item/media/batch {\"delete_file\":0,\"media_guids\":[\"media-3\"]}", sent[2]);
            Assert.Equal("DELETE /v/api/v1/scrap/item-1 {\"media_guids\":[]}", sent[3]);
            Assert.Equal("DELETE /v/api/v1/scrap/item-1 {\"media_guids\":[\"media-1\"]}", sent[4]);
            Assert.Equal("POST /v/api/v1/person/refresh {\"guid\":\"person-1\",\"refresh_mode\":0}", sent[5]);
            Assert.Equal("POST /v/api/v1/person/getEditDetail {\"guid\":\"person-1\"}", sent[6]);
            Assert.Equal("POST /v/api/v1/person/saveEditDetail {\"guid\":\"p1\",\"name\":\"演员\"}", sent[7]);
            foreach (var request in transport.Requests) Assert.DoesNotContain(Secret, request.Uri.AbsoluteUri);
        });

        Test("飞牛管理剧集与人物协议：-5/-16 权限失败保留错误码且不回显服务端凭据", () =>
        {
            foreach (var code in new[] { -5, -16 })
            {
                using var transport = new FixtureTransport(request =>
                {
                    CheckSignature(request);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent("{\"code\":" + code + ",\"msg\":\"" + Secret + "\"}") };
                });
                using var http = new FnNasHttp(transport, disposeHandler: false);
                var client = new FnNasClient(http);
                var batch = Assert.Catch<FnNasApiException>(() => client.BatchRescrapAsync(Connection,
                    FnNasItemActions.BatchRescrap("t", [new FnNasEpisodeChange("m", 1, 1)])).GetAwaiter().GetResult());
                Assert.Equal(code, batch.Code);
                Assert.DoesNotContain(Secret, batch.ToString());
                var person = Assert.Catch<FnNasApiException>(() => client.RefreshPersonAsync(Connection,
                    FnNasItemActions.PersonRefresh("p", FnNasItemActions.RefreshMissing)).GetAwaiter().GetResult());
                Assert.Equal(code, person.Code);
                Assert.DoesNotContain(Secret, person.ToString());
                Assert.Equal(2, transport.Requests.Count);
            }
        });

        Test("飞牛文件视图模型：扩展字段解析保留类型、刮削标识与季集号", () =>
        {
            var value = JsonNode.Parse("""
                {"guid":"item-1","media_guid":"media-1","file_name":"S01E02.mkv","filename":"S01E02.mkv",
                 "path":"/tv/Show/S01E02.mkv","file_path":"/tv/Show/S01E02.mkv","type":"Episode","trim_id":"trim-7",
                 "poster":"/poster/x.webp","season_number":1,"episode_number":2,"blacked":1}
                """)!.AsObject();
            var file = FnNasRemovedFileDirectory.From(new JsonObject { ["mdb_name"] = "剧集库", ["dir"] = "/tv", ["list"] = new JsonArray(value) }).AllEntries.Single();
            Assert.Equal("item-1", file.Guid);
            Assert.Equal("media-1", file.MediaGuid);
            Assert.Equal("S01E02.mkv", file.FileName);
            Assert.Equal("Episode", file.NativeType);
            Assert.True(file.IsScraped);
            Assert.True(file.Blacked);
            Assert.True(file.IsRemoved);
            Assert.Equal("trim-7", file.TrimId);
            Assert.Equal(1, file.SeasonNumber);
            Assert.Equal(2, file.EpisodeNumber);
            Assert.Equal("/poster/x.webp", file.Poster);
        });

        Test("飞牛文件视图匹配正文：单文件点名 media_guid，剧集按 DG/OG/kG 附季集号与类型", () =>
        {
            var result = new FnNasScrapResult("剧", "tmdb", "123", "TV", "");
            var episode = FnNasItemActions.FileRescrap("item-1", result, "media-1", 1, 2);
            Assert.Equal("""{"item_guid":"item-1","source":"tmdb","source_id":"123","type":"TV","media_guids":["media-1"],"season_number":1,"episode_number":2,"scrap_tv_type":"SingleEpisode"}""",
                episode.ToJsonString());
            // 季号缺失且集号已知 → 归第 1 季；集号未知 → -1 且 MultiEpisode。
            Assert.Equal("""{"item_guid":"item-1","source":"tmdb","source_id":"123","type":"TV","media_guids":["media-1"],"season_number":1,"episode_number":3,"scrap_tv_type":"SingleEpisode"}""",
                FnNasItemActions.FileRescrap("item-1", result, "media-1", null, 3).ToJsonString());
            Assert.Equal("""{"item_guid":"item-1","source":"tmdb","source_id":"123","type":"TV","media_guids":["media-1"],"season_number":-1,"episode_number":-1,"scrap_tv_type":"MultiSeasonMultiEpisode"}""",
                FnNasItemActions.FileRescrap("item-1", result, "media-1", null, null).ToJsonString());
            Assert.Equal("""{"item_guid":"item-1","source":"tmdb","source_id":"123","type":"TV","media_guids":["media-1"],"season_number":2,"episode_number":-1,"scrap_tv_type":"MultiEpisode"}""",
                FnNasItemActions.FileRescrap("item-1", result, "media-1", 2, null).ToJsonString());
            var movie = FnNasItemActions.FileRescrap("item-2", new FnNasScrapResult("电影", "tmdb", "456", "Movie", ""), "media-2");
            Assert.Equal("""{"item_guid":"item-2","source":"tmdb","source_id":"456","type":"Movie","media_guids":["media-2"]}""",
                movie.ToJsonString());
            Assert.Equal("MultiEpisode", FnNasItemActions.ScrapTvType(-1, 5));
            Assert.Equal("SingleEpisode", FnNasItemActions.ScrapTvType(0, 5));
        });
    }
}
