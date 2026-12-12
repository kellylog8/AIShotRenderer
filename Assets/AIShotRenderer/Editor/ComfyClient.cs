using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AIShotRenderer
{
    public class ComfyException : Exception
    {
        public ComfyException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>ComfyUI HTTP API: 업로드, 실행, 완료 확인, 다운로드.</summary>
    public class ComfyClient
    {
        const string UploadSubfolder = "AIShotRenderer";
        const int PollIntervalMs = 1000;
        const int MaxPollFailures = 5;

        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        readonly string baseUrl;

        public ComfyClient(string serverUrl) => baseUrl = serverUrl.Trim().TrimEnd('/');

        /// <returns>LoadImage 노드의 image 값으로 쓸 이름.</returns>
        public async Task<string> UploadImageAsync(byte[] png, string fileName, CancellationToken token)
        {
            // form은 SendAsync가 정리하므로 여기서 using을 쓰지 않는다.
            var form = new MultipartFormDataContent();
            var image = new ByteArrayContent(png);
            image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            // form.Add(content, name, fileName)은 filename* 헤더도 자동으로 추가하는데, 거기서는 따옴표가
            // 파일 이름의 일부(%22)가 된다. 헤더를 직접 만들어 filename만 한 번 감싸서 보낸다.
            image.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
            {
                Name = "\"image\"",
                FileName = $"\"{fileName}\""
            };
            form.Add(image);
            form.Add(new StringContent(UploadSubfolder), "\"subfolder\"");
            form.Add(new StringContent("input"), "\"type\"");

            JObject response = ParseObject(await SendAsync(HttpMethod.Post, "/upload/image", form, token));
            string name = (string)response["name"];
            string subfolder = (string)response["subfolder"];
            return string.IsNullOrEmpty(subfolder) ? name : $"{subfolder}/{name}";
        }

        public async Task<string> QueuePromptAsync(JObject workflow, CancellationToken token)
        {
            var body = new JObject { ["prompt"] = workflow, ["client_id"] = Guid.NewGuid().ToString("N") };
            JObject response = ParseObject(await SendAsync(HttpMethod.Post, "/prompt", Json(body), token));
            return (string)response["prompt_id"] ?? throw new ComfyException("ComfyUI가 prompt_id를 돌려주지 않았습니다.");
        }

        /// <summary>실행이 끝날 때까지 기다린다. 취소되거나 시간이 넘으면 서버 작업도 멈춘다.</summary>
        /// <returns>지정한 출력 노드의 첫 번째 이미지 정보.</returns>
        public async Task<JObject> WaitForImageAsync(string promptId, string outputNodeId, int timeoutSeconds,
            Action<float> onElapsed, CancellationToken token)
        {
            DateTime start = DateTime.UtcNow;
            int failures = 0;

            try
            {
                while (true)
                {
                    await Task.Delay(PollIntervalMs, token);
                    float elapsed = (float)(DateTime.UtcNow - start).TotalSeconds;
                    onElapsed?.Invoke(elapsed);
                    if (elapsed > timeoutSeconds)
                        throw new TimeoutException($"{timeoutSeconds}초 안에 끝나지 않아 중단했습니다. 설정에서 제한 시간을 늘릴 수 있습니다.");

                    JObject history;
                    try
                    {
                        history = ParseObject(await SendAsync(HttpMethod.Get, $"/history/{promptId}", null, token));
                        failures = 0;
                    }
                    catch (ComfyException) when (++failures < MaxPollFailures)
                    {
                        continue; // 일시적인 연결 실패는 다음 확인 때 다시 시도한다.
                    }

                    if (history[promptId] is JObject entry)
                        return ReadResult(entry, outputNodeId);
                }
            }
            catch (Exception e) when (e is OperationCanceledException || e is TimeoutException)
            {
                await StopOnServerAsync(promptId);
                throw;
            }
        }

        public Task<byte[]> DownloadImageAsync(JObject image, CancellationToken token)
        {
            string Query(string key) => Uri.EscapeDataString((string)image[key] ?? "");
            string path = $"/view?filename={Query("filename")}&subfolder={Query("subfolder")}&type={Query("type")}";
            return SendAsync(HttpMethod.Get, path, null, token);
        }

        static JObject ReadResult(JObject entry, string outputNodeId)
        {
            if ((string)entry["status"]?["status_str"] == "error")
                throw new ComfyException(DescribeExecutionError(entry["status"]["messages"] as JArray));

            return entry["outputs"]?[outputNodeId]?["images"]?.FirstOrDefault() as JObject
                ?? throw new ComfyException($"실행은 끝났지만 출력 노드 '{outputNodeId}'에 이미지가 없습니다.");
        }

        static string DescribeExecutionError(JArray messages)
        {
            foreach (JToken message in messages ?? new JArray())
            {
                if ((string)message[0] == "execution_interrupted") return "ComfyUI에서 실행이 중단되었습니다.";
                if ((string)message[0] == "execution_error")
                {
                    JToken detail = message[1];
                    return $"노드 {detail["node_id"]} ({detail["node_type"]}) 오류: {((string)detail["exception_message"])?.Trim()}";
                }
            }
            return "ComfyUI 실행 중 알 수 없는 오류가 발생했습니다.";
        }

        async Task StopOnServerAsync(string promptId)
        {
            try
            {
                // 대기 중이면 큐에서 빼고, 실행 중이면 이 작업만 중단한다.
                await SendAsync(HttpMethod.Post, "/queue", Json(new JObject { ["delete"] = new JArray(promptId) }), CancellationToken.None);
                await SendAsync(HttpMethod.Post, "/interrupt", Json(new JObject { ["prompt_id"] = promptId }), CancellationToken.None);
            }
            catch (ComfyException e)
            {
                UnityEngine.Debug.LogWarning($"[AI Shot Renderer] ComfyUI 작업을 중단하지 못했습니다: {e.Message}");
            }
        }

        /// <summary>
        /// 요청을 보내고 content까지 정리한다. 호출하는 쪽에서 content를 다시 Dispose하면 안 된다.
        /// Unity의 Mono에서는 MultipartContent를 두 번 Dispose하면 NullReferenceException이 난다.
        /// </summary>
        async Task<byte[]> SendAsync(HttpMethod method, string path, HttpContent content, CancellationToken token)
        {
            try
            {
                using (var request = new HttpRequestMessage(method, baseUrl + path) { Content = content })
                using (HttpResponseMessage response = await Http.SendAsync(request, token))
                {
                    byte[] body = await response.Content.ReadAsByteArrayAsync();
                    if (!response.IsSuccessStatusCode)
                        throw new ComfyException(DescribeHttpError(path, (int)response.StatusCode, Encoding.UTF8.GetString(body)));
                    return body;
                }
            }
            catch (HttpRequestException e)
            {
                throw new ComfyException($"ComfyUI({baseUrl})에 연결할 수 없습니다. 실행 중인지, 설정의 주소가 맞는지 확인하세요.", e);
            }
            catch (OperationCanceledException e) when (!token.IsCancellationRequested)
            {
                throw new ComfyException($"ComfyUI 응답 시간이 초과되었습니다: {path}", e);
            }
            catch (Exception e) when (e is UriFormatException || e is InvalidOperationException || e is NotSupportedException || e is ArgumentException)
            {
                throw new ComfyException($"ComfyUI 주소가 올바르지 않습니다: {baseUrl}", e);
            }
        }

        static string DescribeHttpError(string path, int status, string body)
        {
            var text = new StringBuilder($"ComfyUI 오류 {status} ({path})");
            try
            {
                JObject json = JObject.Parse(body);
                if (json["error"] is JObject error) text.Append($"\n{error["message"]} {error["details"]}");
                else if (json["error"] != null) text.Append($"\n{json["error"]}");

                if (json["node_errors"] is JObject nodes)
                    foreach (JProperty node in nodes.Properties())
                        foreach (JToken nodeError in node.Value["errors"] ?? new JArray())
                            text.Append($"\n노드 {node.Name} ({node.Value["class_type"]}): {nodeError["message"]} - {nodeError["details"]}");
            }
            catch (JsonException)
            {
                text.Append("\n" + body.Substring(0, Math.Min(body.Length, 300)));
            }
            return text.ToString();
        }

        static StringContent Json(JObject body) => new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");

        static JObject ParseObject(byte[] body)
        {
            try
            {
                return JObject.Parse(Encoding.UTF8.GetString(body));
            }
            catch (JsonException e)
            {
                throw new ComfyException("ComfyUI 응답을 해석할 수 없습니다. 주소가 ComfyUI가 맞는지 확인하세요.", e);
            }
        }
    }
}
