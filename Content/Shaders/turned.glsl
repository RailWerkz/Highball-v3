// A place or a way turned by a unit quaternion given as its x, y and z, its w never below zero (WorldRenderer: a moving bridge's part).
vec3 turnedBy(vec3 turn, vec3 v)
{
    float w = sqrt(max(1.0 - dot(turn, turn), 0.0));
    return v + 2.0 * cross(turn, cross(turn, v) + w * v);
}
