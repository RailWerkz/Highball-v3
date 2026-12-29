// The chain link fences' metal, lit (fence.frag, fence_pipe.frag): hot-dip galvanized steel gone dull in the weather, or
// painted.

const vec3 Zinc = vec3(0.36, 0.375, 0.385);
const float ZincMetal = 0.5;
const float ZincRough = 0.5;
const vec3 Black = vec3(0.022, 0.022, 0.023);
const vec3 Green = vec3(0.016, 0.055, 0.030);

bool painted()
{
    return pc.look.z > 0.5;
}

// (So much of the zinc's own colour: its texture's, over what that comes to on the whole.)
vec3 litMetal(vec3 relative, vec3 n, float rough, vec3 tone)
{
    float dist = length(relative);
    vec3 view = relative / max(dist, 1e-3);
    Surface s;
    s.albedo = pc.look.z > 1.5 ? Green : painted() ? Black : Zinc * tone;
    s.metallic = painted() ? 0.0 : ZincMetal;
    s.roughness = rough;
    s.normal = n;
    s.view = -view;
    s.occlusion = 1.0;
    s.specular = 1.0;
    weatherSurface(s, relative, relative + pc.camera.xyz, VehicleKind, n);
    vec3 sun = pc.sun.xyz;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(relative, n, sun)) + shadeAmbient(s, sun, relative) + shadeLocalLights(s, relative);
    return applyAir(applyFog(color, view, dist, pc.camera.y, sun), relative);
}
