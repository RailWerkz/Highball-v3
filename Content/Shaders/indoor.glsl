// The light all round inside the buildings' rooms (IndoorLight): what of the daylight gets in by their open doors, and what of their lamps'
// light bounces off their floors and walls, from the probes round a point, worked out ahead; in place of the sky's, which a roof keeps out.
// Out of an open way it carries on, giving way to the sky's. Include after lighting.glsl and shadows.glsl.

layout(std430, set = 2, binding = 15) readonly buffer IndoorProbes
{
    uint indoorProbes[]; // each five words of half floats: the lamps' light (rgb) and the way it comes from (xyz), the daylight and its way
};

struct IndoorLit
{
    vec3 lamps;    // their bounced light, its mean over every way
    vec3 lampsWay; // the way it comes from, in the world's axes: 0 long from all round, 1 all from there
    vec3 day;
    vec3 dayWay;
};

// How deep in from a room's side what's in its walls can be: a shut door's curtain's outside, a window's.
const float InWall = 0.4;

// The room whose light falls on a surface at a point facing n (nought: air), where it is in it, and how much of its light it has: all in it,
// none out of it but in front of its open ways, less the further out. What faces out from in its walls, or is out past a shut door in its way,
// is in the next room or out of doors.
float roomShare(vec3 relative, vec3 n, out int r, out vec2 at)
{
    r = roomOf(relative, at);
    if (r >= 0)
    {
        vec2 across = shadow.roomTurn[r].xy, along = vec2(-across.y, across.x);
        vec2 deep = shadow.roomHalf[r].xy - abs(at);
        bool side = deep.x < deep.y;
        float d = side ? deep.x : deep.y;
        if (d > InWall)
            return 1.0;
        vec2 out_ = side ? across * sign(at.x) : along * sign(at.y);
        bool past = dot(n.xz, out_) > 0.15;
        if (!past)
        {
            float by = side ? at.y : at.x;
            ivec2 ways = waysOf(r, side ? (at.x > 0.0 ? 1 : 0) : (at.y > 0.0 ? 3 : 2));
            for (int w = ways.x; w < ways.y && !past; w++)
            {
                vec4 hole = shadow.roomWays[w];
                past = d <= hole.w && hole.w < 1e8 && by > hole.x && by < hole.y && relative.y < hole.z;
            }
        }

        if (!past)
            return 1.0;
        relative.xz += out_ * (d + 0.05);
        r = roomOf(relative, at);
        if (r >= 0)
            return 1.0;
    }

    vec2 near = relative.xz - shadow.rooms.yz;
    if (dot(near, near) > shadow.rooms.w)
        return 0.0;
    float most = 0.0;
    vec2 best = vec2(0.0);
    int rooms = int(shadow.rooms.x);
    for (int k = 0; k < rooms; k++)
    {
        vec3 d = relative - shadow.roomPlace[k].xyz;
        vec2 across = shadow.roomTurn[k].xy, along = vec2(-across.y, across.x);
        vec2 its = vec2(dot(d.xz, across), dot(d.xz, along));
        vec2 off = abs(its) - shadow.roomHalf[k].xy;
        bool side = off.x > off.y;
        float e = max(off.x, off.y);
        if (e < 0.0 || e > 6.0 || d.y > 1.0 || d.y < -shadow.roomHalf[k].w)
            continue;
        float by = side ? its.y : its.x;
        vec2 out_ = side ? across * sign(its.x) : along * sign(its.y);
        ivec2 ways = waysOf(k, side ? (its.x > 0.0 ? 1 : 0) : (its.y > 0.0 ? 3 : 2));
        for (int w = ways.x; w < ways.y; w++)
        {
            vec4 hole = shadow.roomWays[w];
            // (Shut, or only on into the next room.)
            if (hole.w < 1e8 || hole.w > 1.5e9)
                continue;
            float wide = clamp((hole.y - hole.x) * 0.3, 0.3, 1.5);
            float beside = max(max(hole.x - by, by - hole.y), max(relative.y - hole.z, 0.0));
            float share = clamp(1.0 - e / (wide * 4.0), 0.0, 1.0) / (1.0 + e * e / (wide * wide)) * clamp(1.0 - beside / (e + 0.02), 0.0, 1.0);
            share *= clamp(1.0 - dot(n.xz, out_), 0.0, 1.0);
            if (share > most)
            {
                most = share;
                r = k;
                best = its;
            }
        }
    }

    at = best;
    return most;
}

// The light of the room round a point, read a little way out along its normal (off the wall it's on), and how much of it falls there (roomShare); the rest is the sky's.
float indoorLight(vec3 relative, vec3 n, out IndoorLit lit)
{
    vec2 at;
    int r;
    float share = shadow.rooms.x > 0.5 ? roomShare(relative, n, r, at) : 0.0;
    if (share <= 0.0 || shadow.roomProbes[r].x < 1.5)
        return 0.0;
    vec2 across = shadow.roomTurn[r].xy;
    ivec3 count = ivec3(shadow.roomProbes[r].xyz);
    vec3 place = vec3(at.x, relative.y - shadow.roomPlace[r].y, at.y) + vec3(dot(n.xz, across), n.y, dot(n.xz, vec2(-across.y, across.x))) * 0.4;
    vec3 g = clamp((place - shadow.roomProbeFirst[r].xyz) * shadow.roomProbeStep[r].xyz, vec3(0.0), vec3(count - 1));
    ivec3 low = min(ivec3(g), count - 2);
    vec3 f = g - vec3(low);
    int first = int(shadow.roomProbes[r].w) + (low.x + count.x * (low.y + count.y * low.z)) * 5;
    vec3 lamps = vec3(0.0), lampsWay = vec3(0.0), dayWay = vec3(0.0);
    float day = 0.0;
    for (int k = 0; k < 8; k++)
    {
        ivec3 o = ivec3(k & 1, (k >> 1) & 1, k >> 2);
        vec3 w3 = mix(1.0 - f, f, vec3(o));
        float w = w3.x * w3.y * w3.z;
        int p = first + (o.x + count.x * (o.y + count.y * o.z)) * 5;
        vec2 a = unpackHalf2x16(indoorProbes[p]), b = unpackHalf2x16(indoorProbes[p + 1]), c = unpackHalf2x16(indoorProbes[p + 2]);
        vec2 d = unpackHalf2x16(indoorProbes[p + 3]), e = unpackHalf2x16(indoorProbes[p + 4]);
        vec3 its = vec3(a, b.x);
        lamps += its * w;
        lampsWay += vec3(b.y, c) * (dot(its, vec3(0.2126, 0.7152, 0.0722)) * w);
        day += d.x * w;
        dayWay += vec3(d.y, e) * (d.x * w);
    }

    lampsWay /= max(dot(lamps, vec3(0.2126, 0.7152, 0.0722)), 1e-6);
    dayWay /= max(day, 1e-6);
    vec2 along = vec2(-across.y, across.x);
    lit.lamps = lamps * shadow.roomLamps.x;
    lit.lampsWay = vec3(across * lampsWay.x + along * lampsWay.z, lampsWay.y).xzy;
    // (As much daylight as falls on a wall facing out of doors: half the sky's, half the ground's.)
    lit.day = (Zenith * 0.9 + Horizon * 0.45 + sky.groundLit.rgb) * (0.5 * day);
    lit.dayWay = vec3(across * dayWay.x + along * dayWay.z, dayWay.y).xzy;
    return share;
}

// How much of a light's mean falls on a surface facing n, that comes from a way as much as its length says (Hazel's fit: never below nought).
float indoorToward(vec3 way, vec3 n)
{
    float k = min(length(way), 0.99);
    float q = 0.5 + 0.5 * clamp(dot(way, n) / max(k, 1e-4), -1.0, 1.0);
    float power = 1.0 + 2.0 * k;
    float flat_ = (1.0 - k) / (1.0 + k);
    return flat_ + (1.0 - flat_) * (power + 1.0) * pow(q, power);
}

vec3 indoorIrradiance(IndoorLit lit, vec3 n)
{
    return lit.lamps * indoorToward(lit.lampsWay, n) + lit.day * indoorToward(lit.dayWay, n);
}

// All the light from round about: the sky's (shadeSky), or in a building's room the room's, one giving way to the other at its open ways.
vec3 shadeAmbient(Surface s, vec3 sun, vec3 relative)
{
    IndoorLit lit;
    float share = indoorLight(relative, s.normal, lit);
    if (share <= 0.0)
        return shadeSky(s, sun);
    float nv = max(dot(s.normal, s.view), 0.0);
    vec3 f0 = surfaceF0(s);
    vec2 brdf = environmentBrdf(s.roughness, nv);
    vec3 back = f0 * brdf.x + brdf.y;
    vec3 mirror = normalize(mix(reflect(-s.view, s.normal), s.normal, s.roughness * s.roughness));
    float horizon = clamp(1.0 + dot(mirror, s.normal), 0.0, 1.0);
    vec3 specular = indoorIrradiance(lit, mirror) * back * horizon * horizon * s.specular;
    vec3 diffuse = indoorIrradiance(lit, s.normal) * s.albedo * (1.0 - s.metallic) * (1.0 - back);
    vec3 indoors = (diffuse + specular) * s.occlusion;
    return share < 1.0 ? mix(shadeSky(s, sun), indoors, share) : indoors;
}
