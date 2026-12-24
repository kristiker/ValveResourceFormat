#version 460

// Samples per pixel of the framebuffer that is read
#define D_MSAA_SAMPLES 1

// Without multisampling the framebuffer is a plain texture. The last argument of its texelFetch is a mip level
// instead of a sample, and both are 0 then, so a loop over the samples reads either kind.
#if (D_MSAA_SAMPLES > 1)
    #define sampler2DSamples sampler2DMS
#else
    #define sampler2DSamples sampler2D
#endif
