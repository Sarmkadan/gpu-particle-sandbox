#version 430 core

// Pulls position straight out of the SSBO the compute stage just wrote.
struct Particle
{
    vec2 position;
    vec2 velocity;
    float life;
    float _pad0;
    float _pad1;
    float _pad2;
};

layout(std430, binding = 0) buffer Particles
{
    Particle particles[];
};

out float vLife;
out float vVelocityMagnitude;

// Aspect correction: (1/aspect, 1) for landscape, (1, aspect) for portrait.
uniform vec2 uViewScale;

void main()
{
    Particle p = particles[gl_VertexID];
    vLife = p.life;
    vVelocityMagnitude = length(p.velocity);
    gl_Position = vec4(p.position * uViewScale, 0.0, 1.0);
    gl_PointSize = 2.0;
}
