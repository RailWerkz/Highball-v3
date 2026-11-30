// Normal maps laid on a surface without tangents of its own (plant_maps.glsl, vehicle.frag).

// A frame from the screen's derivatives of where a pixel is and its texture's place (Schüler, "Normal Mapping Without Precomputed
// Tangents", 2013): tangent, bitangent, the normal.
mat3 cotangentFrame(vec3 n, vec3 p, vec2 uv)
{
    vec3 dp1 = dFdx(p);
    vec3 dp2 = dFdy(p);
    vec2 duv1 = dFdx(uv);
    vec2 duv2 = dFdy(uv);
    vec3 dp2perp = cross(dp2, n);
    vec3 dp1perp = cross(n, dp1);
    vec3 t = dp2perp * duv1.x + dp1perp * duv2.x;
    vec3 b = dp2perp * duv1.y + dp1perp * duv2.y;
    float invmax = inversesqrt(max(dot(t, t), dot(b, b)) + 1e-20);
    return mat3(t * invmax, b * invmax, n);
}
