// Inside the cab ridden in, in the cab view (CabInside; VehicleMeshes.Inside: the box round its windows, down to its floor), so what's in
// the air outside, snow, motes, the plows' chunks and powder and the exhaust, is kept out of it.

// How far along a ray from the eye (its way, a unit vector) it leaves the cab's box (centre: its middle relative to the eye, w 1 where
// there's one; turn: its turn, a quaternion; half: half its size): 0 where there's none, or the eye's outside it.
float cabExit(vec3 dir, vec4 centre, vec4 turn, vec4 half_)
{
    if (centre.w < 0.5)
        return 0.0;
    // (Into the box's own frame: turned back by the box's turn.)
    vec3 q = -turn.xyz;
    vec3 o = -centre.xyz;
    o += 2.0 * cross(q, cross(q, o) + turn.w * o);
    vec3 d = dir + 2.0 * cross(q, cross(q, dir) + turn.w * dir);
    if (any(greaterThan(abs(o), half_.xyz)))
        return 0.0;
    vec3 safe = vec3(abs(d.x) < 1e-6 ? 1e-6 : d.x, abs(d.y) < 1e-6 ? 1e-6 : d.y, abs(d.z) < 1e-6 ? 1e-6 : d.z);
    vec3 far_ = max((-half_.xyz - o) / safe, (half_.xyz - o) / safe);
    return max(min(far_.x, min(far_.y, far_.z)), 0.0);
}
