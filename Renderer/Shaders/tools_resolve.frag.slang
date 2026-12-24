#version 460

#include "common/utils.slang"
#include "common/multisampling.slang"

// Final image with the tools drawn over it, read as linear colors
uniform sampler2DSamples g_tSourceMsaa;

out vec4 outputColor;

void main()
{
    ivec2 pixelCoords = ivec2(gl_FragCoord.xy);
    vec3 color = vec3(0.0);

    for (int i = 0; i < D_MSAA_SAMPLES; i++)
    {
        color += texelFetch(g_tSourceMsaa, pixelCoords, i).rgb;
    }

    color /= float(D_MSAA_SAMPLES);

    // The target stores gamma colors and is written without sRGB conversion
    outputColor = vec4(SrgbLinearToGamma(color), 1.0);
}
