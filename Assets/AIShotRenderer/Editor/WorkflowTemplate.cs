using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AIShotRenderer
{
    /// <summary>워크플로 JSON을 메모리로 읽어 지정한 값만 바꾼다. 원본 파일은 수정하지 않는다.</summary>
    public class WorkflowTemplate
    {
        public JObject Root { get; }

        WorkflowTemplate(JObject root) => Root = root;

        public static WorkflowTemplate Load(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException($"워크플로 파일이 없습니다: {path}");

            // 날짜처럼 생긴 문자열을 Newtonsoft가 DateTime으로 바꾸지 않게 한다.
            using (var reader = new JsonTextReader(new StreamReader(path)) { DateParseHandling = DateParseHandling.None })
                return new WorkflowTemplate(JObject.Load(reader));
        }

        public JToken Get(NodeInput target)
        {
            if (!(Root[target.nodeId] is JObject node))
                throw new InvalidOperationException($"워크플로에 노드 '{target.nodeId}'이(가) 없습니다. 설정의 노드 ID를 확인하세요.");
            if (!(node["inputs"] is JObject inputs) || inputs[target.inputKey] == null)
                throw new InvalidOperationException($"노드 '{target.nodeId}'에 입력 '{target.inputKey}'이(가) 없습니다.");

            JToken value = inputs[target.inputKey];
            // ["노드 ID", 슬롯] 형태는 다른 노드와의 연결이라 값으로 바꾸면 워크플로가 깨진다.
            if (value is JArray)
                throw new InvalidOperationException($"노드 '{target.nodeId}'의 '{target.inputKey}'은(는) 다른 노드에 연결되어 있어 바꿀 수 없습니다.");
            return value;
        }

        public void Set(NodeInput target, JToken value) => Get(target).Replace(value);
    }
}
