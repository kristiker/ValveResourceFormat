#version 460

// Compacts indirect draw requests by removing invalid draws.
// Each Y lane processes one request, X threads process draws in parallel.
// Requests are stored as [drawCount, startIndex, depthBatch, batchStartIndex].
//
// Requests with a depth batch are also written to the batch, one after the other, when the CPU marked them.
// The batches take the second half of compactDraws. Their draw counts come after the request counts in
// compactDrawCounts, followed by one bit for each marked request, both uploaded before each dispatch.

struct DrawCommand
{
    uint indexCount;
    uint instanceCount;
    uint firstIndex;
    int baseVertex;
    uint baseInstance;
};

layout(std430, binding = 12) readonly buffer DrawCommands
{
    DrawCommand draws[];
};

layout(std430, binding = 8) buffer CompactDrawCommands
{
    DrawCommand compactDraws[];
};

layout(std430, binding = 9) buffer DrawCommandCounts
{
    uint compactDrawCounts[];
};

layout(std430, binding = 15) readonly buffer CompactionRequests
{
    uint compactRequests[];
};

uniform uint g_nDepthBatchCount;

const uint ROWS = 128;
const uint REQUESTS_PER_GROUP = 4;
const uint MASK_WORDS = ROWS / 32;

shared uint g_GroupMaxDrawCount;
shared uint g_BatchOffset[REQUESTS_PER_GROUP];

// Valid draw bits of the current chunk, bit row % 32 of word row / 32
shared uint g_ValidBits[REQUESTS_PER_GROUP][MASK_WORDS];

layout (local_size_x = ROWS, local_size_y = REQUESTS_PER_GROUP, local_size_z = 1) in;
void main()
{
    uint row = gl_LocalInvocationID.x;
    uint y = gl_LocalInvocationID.y;
    uint requestIndex = gl_WorkGroupID.x * REQUESTS_PER_GROUP + y;
    bool isActiveRequest = requestIndex < compactRequests.length() / 4;

    // Inactive lanes keep drawCount=0 so they harmlessly pass through barriers
    uint drawCount = 0;
    uint startIndex = 0;
    uint batchIndex = 0;
    uint batchStartIndex = 0;
    bool isBatched = false;

    if (isActiveRequest)
    {
        drawCount = compactRequests[requestIndex * 4 + 0];
        startIndex = compactRequests[requestIndex * 4 + 1];

        uint requestCount = compactRequests.length() / 4;
        uint marked = compactDrawCounts[requestCount + g_nDepthBatchCount + requestIndex / 32];

        batchIndex = requestCount + compactRequests[requestIndex * 4 + 2];
        batchStartIndex = draws.length() + compactRequests[requestIndex * 4 + 3];
        isBatched = (marked & (1u << (requestIndex % 32))) != 0;
    }

    if (row == 0 && y == 0)
    {
        g_GroupMaxDrawCount = 0;
    }

    memoryBarrierShared();
    barrier();

    atomicMax(g_GroupMaxDrawCount, drawCount);

    memoryBarrierShared();
    barrier();

    uint maxDrawCount = g_GroupMaxDrawCount;
    uint word = row / 32;
    uint bit = 1u << (row % 32);
    uint validCount = 0;

    // Compact each chunk of ROWS draws in draw order by counting the valid bits below this row
    for (uint chunk = 0; chunk < maxDrawCount; chunk += ROWS)
    {
        if (row < MASK_WORDS)
        {
            g_ValidBits[y][row] = 0;
        }

        memoryBarrierShared();
        barrier();

        uint i = chunk + row;
        DrawCommand cmd = DrawCommand(0, 0, 0, 0, 0);
        bool valid = false;

        if (i < drawCount)
        {
            cmd = draws[startIndex + i];
            valid = cmd.indexCount != 0 && cmd.instanceCount != 0;
        }

        if (valid)
        {
            atomicOr(g_ValidBits[y][word], bit);
        }

        memoryBarrierShared();
        barrier();

        uint offsetInChunk = bitCount(g_ValidBits[y][word] & (bit - 1));
        uint chunkTotal = 0;

        for (uint w = 0; w < MASK_WORDS; w++)
        {
            uint wordCount = bitCount(g_ValidBits[y][w]);

            if (w < word)
            {
                offsetInChunk += wordCount;
            }

            chunkTotal += wordCount;
        }

        if (valid)
        {
            compactDraws[startIndex + validCount + offsetInChunk] = cmd;
        }

        validCount += chunkTotal;

        if (isBatched && row == 0)
        {
            g_BatchOffset[y] = atomicAdd(compactDrawCounts[batchIndex], chunkTotal);
        }

        memoryBarrierShared();
        barrier();

        if (isBatched && valid)
        {
            compactDraws[batchStartIndex + g_BatchOffset[y] + offsetInChunk] = cmd;
        }

        memoryBarrierShared();
        barrier();
    }

    if (isActiveRequest && row == 0 && drawCount != 0)
    {
        compactDrawCounts[requestIndex] = validCount;
    }
}
