#version 330 core
in vec3 sight;
in vec2 scopePosition;
flat in vec3 east;
flat in vec3 meridian;
layout(location = 0) out vec4 outColor;
layout(location = 1) out vec4 outGlow;
#if SSAOLEVEL > 0
layout(location = 2) out vec4 outGNormal;
layout(location = 3) out vec4 outGPosition;
#endif

uniform sampler2D surfaceTex;
uniform sampler2D ringTex;
uniform vec4 body;
uniform vec3 rightAxis;
uniform vec3 upAxis;
uniform vec3 pole;
uniform vec3 sunDir;
uniform vec4 material; // brightness, horizon fade, daylight, spin in turns
uniform float discFraction;
uniform int mapped;
uniform int ringPass;
uniform vec4 ring; // inner, outer, division, opacity
uniform vec4 ringBody;
uniform vec3 ringPole;
uniform int count;
uniform vec4 casters[16];
uniform vec4 air;       // cloud colour and scattering strength
uniform vec4 jets;      // jet count, relative drift, rotating flow direction
uniform vec4 vortex;    // centre and semi-axes in map coordinates
uniform vec3 stormTint;
uniform vec4 bounce;    // direction to the parent and reflected intensity

const float pi = 3.14159265;
const float solarSlope = 0.00462516;

// Exact overlap of the projected solar disc and the intervening body.
// Only partial contacts pay for the two circular segments.
float transmission(vec3 p, vec4 caster, float pixel) {
    vec3 delta = caster.xyz - p;
    float along = dot(delta,sunDir);
    if (along <= 0.0) return 1.0;
    vec3 lateral = delta - along * sunDir;
    float d2 = dot(lateral,lateral);
    float r = caster.w;
    float s = length(vec2(along * solarSlope, .55 * pixel));
    if (d2 >= (r+s)*(r+s)) return 1.0;
    if (d2 <= (r-s)*(r-s)) return r >= s ? 0.0 : 1.0 - r*r/(s*s);
    float d = sqrt(d2);
    vec2 k = clamp((d2 + vec2(s*s-r*r,r*r-s*s))/(2.0*d*vec2(s,r)), -1.0, 1.0);
    vec2 area = acos(k) - k*sqrt(max(vec2(0),1.0-k*k));
    return clamp(1.0 - dot(area,vec2(1.0,r*r/(s*s)))/pi,0.0,1.0);
}

vec4 band(float r) {
    if (r < ring.x || r > ring.y) return vec4(0);
    float width = ring.y-ring.x;
    if (ring.z > ring.x && ring.z < ring.y && abs(r-ring.z)<width*.025) return vec4(0);
    float size = float(textureSize(ringTex,0).x);
    float u = ((r-ring.x)/width*(size-1.0)+.5)/size;
    vec4 value = textureLod(ringTex,vec2(u,.5),0.0);
    value.a *= ring.w;
    return value;
}

// Account for the sun's angular width, including the long footprint at grazing incidence.
float ringLight(vec3 p) {
    if (ring.w <= 0.0) return 1.0;
    float incidence = dot(sunDir,ringPole);
    if (abs(incidence) < 1e-6) return 1.0;
    float d = dot(ringBody.xyz-p,ringPole)/incidence;
    if (d <= 0.0) return 1.0;
    float r = length(p+d*sunDir-ringBody.xyz)/ringBody.w;
    float h = solarSlope*d/(ringBody.w*abs(incidence));
    if (r < ring.x-h || r > ring.y+h) return 1.0;
    return 1.0 - .25*band(r).a - .225*(band(r-.4*h).a+band(r+.4*h).a)
               - .15*(band(r-.8*h).a+band(r+.8*h).a);
}

// Return signed distance to the same apparent disc as the sky catalog, in world units.
float limb(vec3 ray, vec4 globe, out float along) {
    along = dot(globe.xyz,ray);
    return length(globe.xyz-along*ray)-globe.w*along/length(globe.xyz);
}

vec4 drawRing(vec3 ray, float pixel) {
    float view = dot(ray,ringPole);
    if (abs(view)<1e-7) discard;
    float depth = dot(ringBody.xyz,ringPole)/view;
    if (depth <= 0.0) discard;
    vec3 p = depth*ray;
    float r = length(p-ringBody.xyz)/ringBody.w;
    float dr = min(.25*(ring.y-ring.x), fwidth(r));
    vec4 tex = .5*band(r) + .25*(band(r-.35*dr)+band(r+.35*dr));
    if (tex.a <= 0.0) discard;
    float lit = 1.0;
    for(int i=0; i<count; ++i) {
        float along;
        float edge = limb(ray,casters[i],along);
        if (along>0.0 && along<depth) {
            float aa = max(1e-8,pixel*along*.6);
            tex.a *= smoothstep(-aa,aa,edge);
        }
        lit *= transmission(p,casters[i],depth*pixel);
    }
    float incidence = dot(sunDir,ringPole);
    float scatter = .3+.7*sqrt(abs(incidence));
    if (incidence<0.0) scatter *= 1.0-.7*ring.w;
    return vec4(tex.rgb*(.055+material.x*scatter*lit),tex.a*material.y);
}

// Advect alternating belts as two periodic currents. Only their narrow
// boundaries sample both currents. This avoids stretching the original art
// into ever thinner ribbons as the calendar advances.
vec3 clouds(vec2 uv, vec2 dx, vec2 dy) {
    if (jets.x == 0.0) return textureGrad(surfaceTex,vec2(fract(uv.x),uv.y),dx,dy).rgb;
    vec2 local = uv-vortex.xy;
    local.x -= round(local.x);
    local /= vortex.zw;
    float r2 = dot(local,local);
    float tint = 0.0;
    float crest = 0.0;
    if (r2 < 1.0) {
        // Twist the existing cloud detail around an elliptical eye. Two
        // spiral arms roll around it and the edge tapers back into the belt.
        float core = 1.0-r2;
        float twist = core*core*(2.5+.45*jets.z);
        float c = cos(twist), s = sin(twist);
        vec2 swirl = mat2(c,s,-s,c)*local;
        float spiral = dot(vec2(swirl.x*swirl.x-swirl.y*swirl.y,2.0*swirl.x*swirl.y),jets.zw);
        uv += (swirl-local)*vortex.zw;
        tint = core*(.36+.7*spiral+.1*jets.w);
        crest = core*(.12-.4*spiral);
    }
    float belt = abs(fract(.5*jets.x*(uv.y-.5))-.5);
    float direction = belt >= .25 ? 1.0 : -1.0;
    vec2 flow = vec2(fract(uv.x-direction*jets.y),uv.y);
    vec3 colour = textureGrad(surfaceTex,flow,dx,dy).rgb;
    float boundary = abs(belt-.25);
    if (boundary<.05) {
        flow.x = fract(uv.x+direction*jets.y);
        vec3 other = textureGrad(surfaceTex,flow,dx,dy).rgb;
        colour = mix(colour,other,1.0-smoothstep(-.05,.05,boundary));
    }
    return mix(colour,stormTint,tint)*(1.0+crest);
}

vec4 drawGlobe(vec3 ray, float pixel) {
    float distanceToBody = length(body.xyz);
    vec3 toward = -body.xyz/distanceToBody;
    float forward = dot(ray,-toward);
    vec3 offset = (ray/forward+toward)*(distanceToBody/body.w);
    float dist = length(offset);
    float aa = max(1e-7, pixel*distanceToBody/body.w*.6);
    float coverage = 1.0-smoothstep(1.0-aa,1.0+aa,dist);
    // Keep the catalog's tangent radius for exact contact with the legacy
    // silhouette. The visible surface normal follows the curved, near hemisphere.
    float along = dot(body.xyz,ray);
    vec3 delta = along*ray-body.xyz;
    float actual = body.w*inversesqrt(1.0+body.w*body.w/(distanceToBody*distanceToBody));
    vec3 normal = normalize(delta-ray*sqrt(max(0.0,actual*actual-dot(delta,delta))));
    vec3 point = body.xyz+body.w*normal;
    vec3 albedo;
    if (mapped != 0) {
        float u = atan(dot(normal,east),dot(normal,meridian))/(2.0*pi)+.5-material.w;
        float v = .5-asin(clamp(dot(normal,pole),-1.0,1.0))/pi;
        float halfRow = .5/float(textureSize(surfaceTex,0).y);
        vec2 uv = vec2(u,clamp(v,halfRow,1.0-halfRow));
        vec2 dx = dFdx(uv), dy = dFdy(uv);
        dx.x -= round(dx.x);
        dy.x -= round(dy.x);
        albedo = clouds(uv,dx,dy);
    } else {
        vec2 uv = vec2(dot(offset,rightAxis),-dot(offset,upAxis));
        // The silhouette comes from geometry, not the rectangular bitmap's transparent edge.
        albedo = texture(surfaceTex,.5+.5*discFraction*uv/max(1.0,dist/.97)).rgb;
    }
    // A thin shell fits inside the existing padded quad. No extra draw pass.
    float shell = mapped != 0 && dist > .83
        ? air.w*(1.0-smoothstep(1.0,1.014+aa,dist)) : 0.0;
    if (coverage <= 0.0 && shell <= 0.0) discard;
    float lit = ringLight(point);
    // Share of this pixel a nearer body covers. By day both are see-through,
    // so the nearer one hides this one; at night it is opaque and needs no cut.
    float front = 0.0;
    for(int i=0; i<count; ++i) {
        if (material.z>0.0) {
            float z;
            float edge = limb(ray,casters[i],z);
            if (z>0.0 && z<along) {
                // The same antialiased edge the nearer body is drawn with.
                float w = pixel*z*.6;
                float cover = 1.0-smoothstep(-w,w,edge);
                if (cover >= 1.0) discard;
                front = 1.0-(1.0-front)*(1.0-cover);
            }
        }
        lit *= transmission(point,casters[i],pixel*distanceToBody);
    }
    float cosine = dot(normal,sunDir);
    float diffuse = sqrt(max(0.0,cosine)) * smoothstep(-.08,.1,cosine);
    float light = material.x*(.055+.945*lit*diffuse);
    float sky = .45*material.z;
    float opacity = clamp((1.45*light-sky)/(1.0-sky)+1.0-material.z,0.,1.);
    if(dot(ray,sunDir)>.999988) opacity=1.0;
    vec3 colour = albedo*light;
    float alpha = coverage*opacity;
    if (shell > 0.0 && cosine > -.18 && lit > 0.0) {
        // Grazing paths brighten the sunlit limb. The shadow mask also
        // attenuates scattering, including eclipses by the rings and moons.
        float path = smoothstep(.83,1.0,dist);
        float sunward = smoothstep(-.18,.32,cosine);
        float scatter = shell*sunward*lit*path*path;
        vec3 haze = mix(air.rgb,vec3(.92,.96,1.0),.68);
        colour = mix(colour,haze,.76*scatter);
        float outside = (1.0-coverage)*scatter*(1.0-material.z*.7);
        colour = mix(colour,haze,outside/max(.0001,alpha+outside));
        alpha += outside;
    } else if (mapped == 0 && bounce.w > 0.0) {
        // Planetshine follows the moon's parent-facing hemisphere. It is
        // strongest where direct sunlight does not already wash it out.
        float reflected = max(0.0,dot(normal,bounce.xyz))*bounce.w*(1.0-diffuse*lit);
        colour += albedo*mix(vec3(1),air.rgb,.68)*reflected;
    }
    // Fade out under the nearer body's edge as it comes in, so the two
    // see-through layers never stack into a dark outline at the contact.
    // Exact when both have the same opacity, as two night sides by day have.
    float a = alpha*material.y;
    return vec4(colour,a*(1.0-front)/max(1e-4,1.0-front*a));
}

void main() {
    // Undo perspective interpolation in clip space so the mask tracks the
    // GUI even when the scene framebuffer runs at a different resolution.
    vec2 lens = scopePosition * gl_FragCoord.w;
    if (dot(lens,lens) > 1.0) discard;
    vec3 ray = normalize(sight);
    float pixel = max(length(dFdx(ray)),length(dFdy(ray)));
    if (ringPass == 0) outColor = drawGlobe(ray,pixel);
    else outColor = drawRing(ray,pixel);
    if (outColor.a < .001) discard;
    outGlow = vec4(0,0,0,outColor.a);
#if SSAOLEVEL > 0
    outGNormal = vec4(0);
    outGPosition = vec4(0,0,0,1);
#endif
}
