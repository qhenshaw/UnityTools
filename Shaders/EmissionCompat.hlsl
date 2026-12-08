// Pipeline-agnostic replacement for HDRP's Emission node (EV100 mode), so UnityTools graphs build for both HDRP and URP.
#ifndef UNITYTOOLS_EMISSION_COMPAT_INCLUDED
#define UNITYTOOLS_EMISSION_COMPAT_INCLUDED

#if !defined(SHADERGRAPH_PREVIEW) && defined(UNIVERSAL_PIPELINE_CORE_INCLUDED)
// URP has no built-in exposure: the scene is pre-exposed at a reference EV100, _HDRPCompatEV (global; 0 = EV 14, where HDRP's
// default auto exposure settles in daylight, limitMax 14).
float _HDRPCompatEV;
// Optional runtime exposure applied in post on top of that (e.g. an HDRP-style auto exposure renderer feature):
// _URPExposureTexture.x is the multiplier relative to the reference EV, used when _URPExposureEnabled is 1.
float _URPExposureEnabled;
TEXTURE2D(_URPExposureTexture);
#endif

void EmissionEV100_float(float3 Color, float EV, float ExposureWeight, out float3 Out)
{
    float3 hdrColor = Color * exp2(EV - 3.0); // ConvertEvToLuminance
#if defined(SHADERGRAPH_PREVIEW)
    Out = hdrColor;
#elif defined(UNIVERSAL_PIPELINE_CORE_INCLUDED)
    float referenceEV = _HDRPCompatEV != 0.0 ? _HDRPCompatEV : 14.0;
    // Exposure weight 1: exposed like the lighting (pre-exposed at the reference EV, then the runtime exposure).
    // Weight 0: constant on screen, so it cancels the runtime exposure, as HDRP's node cancels its pre-exposure.
    float runtimeExposure = _URPExposureEnabled > 0.5 ? max(LOAD_TEXTURE2D(_URPExposureTexture, int2(0, 0)).x, 1e-6) : 1.0;
    Out = lerp(hdrColor * rcp(runtimeExposure), hdrColor * rcp(1.2 * exp2(referenceEV)), ExposureWeight);
#else
    // HDRP: same as its Emission node (the material pre-exposes emission afterwards).
    Out = lerp(hdrColor * GetInverseCurrentExposureMultiplier(), hdrColor, ExposureWeight);
#endif
}

void EmissionEV100_half(half3 Color, half EV, half ExposureWeight, out half3 Out)
{
    float3 o;
    EmissionEV100_float(Color, EV, ExposureWeight, o);
    Out = (half3)o;
}

#endif
