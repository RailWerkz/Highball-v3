// A whole-number hash (lowbias32): every bit of the result stirred by every bit of x, for steady random numbers from integers.
#ifndef HASH_GLSL
#define HASH_GLSL

uint lowbias32(uint x)
{
    x ^= x >> 16;
    x *= 0x7feb352du;
    x ^= x >> 15;
    x *= 0x846ca68bu;
    x ^= x >> 16;
    return x;
}

#endif
