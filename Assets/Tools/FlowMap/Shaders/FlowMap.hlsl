#ifndef VFX_FLOWMAP_INCLUDED
#define VFX_FLOWMAP_INCLUDED

// Flow map helpers. Usable from hand-written shaders and from Shader Graph
// (Custom Function node, Type = File, Name = FlowMapUV or FlowMapDecode).
//
// Encoding written by the Flow Map Baker: RG = flow * 0.5 + 0.5,
// R follows the texture U axis and G follows V.

// Decodes an RG sample into a signed flow vector in [-1, 1].
// Invert is (1, 1) for the default encoding, or -1 on an axis exported inverted.
void FlowMapDecode_float(float2 Encoded, float2 Invert, out float2 Flow)
{
    Flow = (Encoded * 2.0 - 1.0) * Invert;
}

void FlowMapDecode_half(half2 Encoded, half2 Invert, out half2 Flow)
{
    Flow = (Encoded * 2.0 - 1.0) * Invert;
}

// Two-phase flow: offsets UV along the flow over time, in two phases half a cycle apart.
// Sample a texture at UVA and UVB and lerp(A, B, Blend): each phase resets while invisible.
//   Time        - scaled time, one unit = one full cycle
//   Strength    - how far UVs travel per cycle (in UV units)
//   PhaseOffset - per-pixel offset (for example noise) to break up the visible pulsing
void FlowMapUV_float(float2 UV, float2 Flow, float Time, float Strength, float PhaseOffset,
                     out float2 UVA, out float2 UVB, out float Blend)
{
    float phaseA = frac(Time + PhaseOffset);
    float phaseB = frac(Time + PhaseOffset + 0.5);
    UVA = UV - Flow * (Strength * phaseA);
    // The half-texture shift decorrelates the two phases.
    UVB = UV - Flow * (Strength * phaseB) + 0.5;
    // 1 when phase A resets (A hidden), 0 when phase B resets (B hidden).
    Blend = abs(1.0 - 2.0 * phaseA);
}

void FlowMapUV_half(half2 UV, half2 Flow, half Time, half Strength, half PhaseOffset,
                    out half2 UVA, out half2 UVB, out half Blend)
{
    float2 uvA;
    float2 uvB;
    float blend;
    FlowMapUV_float(UV, Flow, Time, Strength, PhaseOffset, uvA, uvB, blend);
    UVA = uvA;
    UVB = uvB;
    Blend = blend;
}

#endif // VFX_FLOWMAP_INCLUDED
