// Pipeline-agnostic replacement for HDRP's Emission node (EV100 mode), so UnityTools graphs build for both HDRP and URP.
#ifndef UNITYTOOLS_EMISSION_COMPAT_INCLUDED
#define UNITYTOOLS_EMISSION_COMPAT_INCLUDED

#if !defined(SHADERGRAPH_PREVIEW) && defined(UNIVERSAL_PIPELINE_CORE_INCLUDED)
// URP has no exposure: _HDRPCompatEV (global, EV100) stands in for it; 0 = EV 14, where HDRP's default auto exposure settles in daylight (limitMax 14).
float _HDRPCompatEV;
#endif

void EmissionEV100_float(float3 Color, float EV, float ExposureWeight, out float3 Out)
{
    float3 hdrColor = Color * exp2(EV - 3.0); // ConvertEvToLuminance
#if defined(SHADERGRAPH_PREVIEW)
    Out = hdrColor;
#elif defined(UNIVERSAL_PIPELINE_CORE_INCLUDED)
    float referenceEV = _HDRPCompatEV != 0.0 ? _HDRPCompatEV : 14.0;
    Out = hdrColor * lerp(1.0, rcp(1.2 * exp2(referenceEV)), ExposureWeight);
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
