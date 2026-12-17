Texture2D Source : register(t0);
SamplerState Linear : register(s0);

cbuffer BlurParams : register(b0)
{
    float2 Step;
    float2 Padding;
};

struct VSOut
{
    float4 Position : SV_Position;
    float2 UV : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    float2 corner = float2((id << 1) & 2, id & 2);
    VSOut output;
    output.Position = float4(corner * 2.0 - 1.0, 0.0, 1.0);
    output.UV = float2(corner.x, 1.0 - corner.y);
    return output;
}

static const float Weights[5] =
{
    0.1887922995, 0.1701358535, 0.1248550344, 0.0746034487, 0.0361735134
};

float4 PSMain(VSOut input) : SV_Target
{
    float4 sum = Source.Sample(Linear, input.UV) * Weights[0];
    [unroll] for (int i = 1; i < 5; i++)
    {
        float2 offset = Step * i;
        sum += Source.Sample(Linear, input.UV + offset) * Weights[i];
        sum += Source.Sample(Linear, input.UV - offset) * Weights[i];
    }
    return sum;
}
