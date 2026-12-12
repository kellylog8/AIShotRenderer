// 깊이 포맷 RenderTexture의 값을 CPU에서 읽을 수 있는 RFloat 텍스처로 그대로 옮긴다.
Shader "Hidden/AIShotRenderer/CopyRawDepth"
{
    Properties
    {
        // 이 선언이 없으면 Graphics.Blit이 원본을 연결하지 못해 기본 회색 텍스처가 읽힌다.
        _MainTex ("Depth", 2D) = "black" {}
    }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D_float _MainTex;

            float4 frag(v2f_img i) : SV_Target
            {
                return float4(tex2D(_MainTex, i.uv).r, 0, 0, 1);
            }
            ENDCG
        }
    }
}
