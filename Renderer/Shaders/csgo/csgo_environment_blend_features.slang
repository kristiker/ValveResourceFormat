#version 460

#define F_DETAIL_NORMAL 0
#define F_ALPHA_TEST 0
#define F_DEPTH_BIAS 0

// Set from the parameters of the material
#define S_BIPLANAR 0 // A texture is projected along the world axes
#define S_SNOW 0 // A layer is snow

// Layers
#define F_ENABLE_LAYER_3 0
#define F_BLEND_EFFECTS_2 0
#define F_BLEND_EFFECTS_3 0
#define F_SHARED_COLOR_OVERLAY 0
#define F_USE_NEW_BLENDING 0 // Height-band method instead of normalized two-height blend
