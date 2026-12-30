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
uniform sampler2D sunTex; // the game's own sun texture
uniform int sunShape;     // 1 when sunTex is bound
uniform sampler2D skyTex;  // the game's sky colours, by sun height and view height
uniform sampler2D glowTex; // the game's glow around the sun, by sun height and distance
uniform int skyKnown;      // 1 when both sky textures are bound
uniform vec4 skyLook;      // sky daylight, sunset shift, eye height above sea level, base fog
uniform vec4 skyFog;       // fog colour
uniform vec2 flatFog;      // flat fog density and start height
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
uniform vec4 atmosphere; // weather opacity, seeing offset across and up in radians, air on

const float pi = 3.14159265;
const float solarSlope = 0.00462516;

// The air in front of the body, per pixel, so a wide globe reddens along its
// lower limb only. Same numbers as SkyAtmosphere on the CPU side.
const vec3 extinction = vec3(.06,.10,.17); // magnitudes per airmass, red, green, blue
const float dayVeilDepth = .28768207;      // -ln(1 - .25): a quarter veiled at the zenith

float airmass(float altitude) {
    float a = clamp(altitude,0.0,90.0);
    return 1.0/(sin(radians(a))+.50572*pow(a+6.07995,-1.6364));
}

// Counted from the zenith, where the rest of this shader was tuned.
vec4 throughAir(vec4 colour, vec3 ray) {
    if (atmosphere.w <= 0.0) return colour;
    float x = airmass(degrees(asin(clamp(ray.y,-1.0,1.0))));
    float day = clamp(material.z,0.0,1.0);
    vec3 tint = pow(vec3(10.0),-.4*extinction*max(0.0,x-1.0))
        * vec3(1.0-.12*day,1.0-.05*day,1.0);
    float zenith = 1.0-day*(1.0-exp(-dayVeilDepth));
    float veil = (1.0-day*(1.0-exp(-dayVeilDepth*x)))/max(1e-4,zenith);
    // The veils lower the opacity so a body fades into the bright sky, but
    // a body in front of the sun still hides it: no veil within 3.2 degrees
    // of the sun, which covers the opaque core of the sun the game draws.
    float nearSun = smoothstep(.997564,.998441,dot(ray,sunDir));
    float alpha = mix(colour.a*clamp(veil,0.0,1.0)*atmosphere.x,colour.a,nearSun);
    return vec4(colour.rgb*tint,alpha);
}

// The seeing shifts the whole image a little. Only an eyepiece shows it.
vec3 seeing(vec3 ray) {
    if (atmosphere.y == 0.0 && atmosphere.z == 0.0) return ray;
    vec3 across = cross(vec3(0,1,0),ray);
    float size = length(across);
    across = size > 1e-5 ? across/size : vec3(1,0,0);
    vec3 up = cross(ray,across);
    return normalize(ray-atmosphere.y*across-atmosphere.z*up);
}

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

// How much of the sun the game draws lies along this ray, 0 to 1. The game
// draws the sun as a 256-pixel quad scaled by 0.04 at 50 blocks, turned to
// face the eye with one edge level, so its half-width on the tangent plane
// is 5.12/50. Reading the texture's own alpha makes a body cover exactly the
// shape that is drawn, rather than a disc around it.
float drawnSun(vec3 ray) {
    float d = dot(ray,sunDir);
    if (d <= 0.0) return 0.0;
    if (sunShape == 0) return smoothstep(.997564,.998441,d);
    vec3 right = normalize(vec3(sunDir.z,0.0,-sunDir.x)+vec3(1e-6,0.0,0.0));
    vec3 up = cross(sunDir,right);
    vec2 st = vec2(dot(ray,right),dot(ray,up))/d/(2.0*.1024)+.5;
    if (any(lessThan(st,vec2(0.0))) || any(greaterThan(st,vec2(1.0)))) return 0.0;
    return texture(sunTex,st).a;
}

// The sky the game paints along this ray, without the sun quad: its colour
// by sun height and view height, the glow around the sun, then fog and dusk
// the way the sky dome mixes them. It leaves out the dither noise and the
// small horizon fog ripples, which matter little up where the sun is seen.
vec3 skyBehind(vec3 ray) {
    vec3 view = normalize(ray*250.0+vec3(0.0,.25*skyLook.z,0.0));
    float u = (sunDir.y+1.0)/2.0;
    float near = 1.0-clamp(distance(ray,sunDir)/6.0,0.0,1.0);
    vec4 glow = texture(glowTex,vec2(clamp(u-2.0*skyLook.y,0.0,1.0),1.0-near));
    vec3 colour = texture(skyTex,vec2(u,pow(max(0.0,1.0-view.y),.25))).rgb;
    colour = colour*(1.0-glow.a)+glow.rgb*glow.a;
    float start = flatFog.x < 0.0 ? flatFog.y+.55*skyLook.z : 0.0;
    float fog = clamp(max(skyLook.w,1.0-1.0/exp((ray.y*250.0-start)*flatFog.x)),0.0,1.0);
    colour = mix(colour,skyFog.rgb,fog);
    colour = mix(colour,skyFog.rgb,1.0-clamp(skyLook.x,0.0,1.0));
#ifdef GODRAYS
#if GODRAYS > 0
    colour *= 1.0-clamp(view.y/4.0+(near/2.0-.3),0.0,.5)*.4*(1.0-fog);
#endif
#endif
    return colour;
}

// Share of the drawn sun this fragment of a globe hides, set by drawGlobe.
float sunHidden = 0.0;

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
    for(int i=0; i<count; ++i) {
        // Opaque nighttime moons already cover the globe. A second cut at
        // their antialiased edge would show sky through the contact.
        if (material.z>0.0) {
            float z;
            float edge = limb(ray,casters[i],z);
            if (z>0.0 && z<along && edge < -pixel*z*.6) discard;
        }
        lit *= transmission(point,casters[i],pixel*distanceToBody);
    }
    float cosine = dot(normal,sunDir);
    float diffuse = sqrt(max(0.0,cosine)) * smoothstep(-.08,.1,cosine);
    float light = material.x*(.055+.945*lit*diffuse);
    float sky = .45*material.z;
    float opacity = clamp((1.45*light-sky)/(1.0-sky)+1.0-material.z,0.,1.);
    // A daylit sky lets a dim limb fade out, but not in front of the sun:
    // where the drawn sun lies behind it, the body hides it (see main), so
    // the sun is bitten by the limb instead of shining through.
    sunHidden = coverage*material.y*drawnSun(ray);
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
    return vec4(colour,alpha*material.y);
}

void main() {
    // Undo perspective interpolation in clip space so the mask tracks the
    // GUI even when the scene framebuffer runs at a different resolution.
    vec2 lens = scopePosition * gl_FragCoord.w;
    if (dot(lens,lens) > 1.0) discard;
    vec3 ray = seeing(normalize(sight));
    float pixel = max(length(dFdx(ray)),length(dFdy(ray)));
    if (ringPass == 0) outColor = drawGlobe(ray,pixel);
    else outColor = drawRing(ray,pixel);
    if (sunHidden > 0.0) {
        // The body hides the sun but not the air in front of it, so the bite
        // takes the body as it is seen against the sky elsewhere: the body
        // over the sky, painted opaque on top of the sun.
        float a = outColor.a;
        float hidden = (1.0-a)*sunHidden;
        vec3 behind = skyKnown != 0 ? skyBehind(ray) : vec3(0.0);
        outColor = vec4((outColor.rgb*a+behind*hidden)/max(1e-4,a+hidden),a+hidden);
    }
    outColor = throughAir(outColor,ray);
    if (outColor.a < .001) discard;
    outGlow = vec4(0,0,0,outColor.a);
#if SSAOLEVEL > 0
    outGNormal = vec4(0);
    outGPosition = vec4(0,0,0,1);
#endif
}
