using System.Numerics;
using AstraTerra.Astronomy;
using AstraTerra.Client.Rendering;
using Xunit;

namespace AstraTerra.Tests.Astronomy;

public sealed class NearBodyShadowTests
{
    private static readonly NearBodyFace Disc = new(2, [-1, -1, -1, -1], 1);
    private static readonly NearBodyFace Ringed = Disc.WithRing(Disc, .3, .49, .2, 1.25, 2.5, 2, .75, .2, 0);
    private static readonly SkyDirection Forward = new(0, 0, 1);
    private static readonly SkyDirection Sun = new(0, 0, -1);

    private static PlacedNearBody Planet(NearBodyFace face)
        => new(new NearBodyEntry("planet", "Parent", NearBodyKind.ParentPlanet, 12, 0, 0, 0, 1, face),
            Forward, Sun, 30, 12, 1);

    private static PlacedNearBody Moon(double distance, SkyDirection direction)
        => new(new NearBodyEntry("moon", "Sibling", NearBodyKind.Moon, 2, 0, 0, 0, 1, Disc),
            direction, Sun, 30, 2, 1, distance);

    [Fact]
    public void A_close_observer_sees_a_wider_near_arc_and_matching_eclipse_rays()
    {
        var face = Disc.WithRing(Disc, .36, .49, .235, 1.74, 3.72, 0, .74, .031, 0);
        var planet = Planet(face) with { AngularDiameterDeg = 22.33 };
        var body = new NearBodyShadows(planet);
        var mesh = NearBodyMeshBuilder.BuildRing(planet, 40, [body]);
        Vector3 Vertex(int sector, int band)
        {
            var i = (sector * 33 + band) * 3;
            return Vector3.Normalize(new Vector3(mesh.xyz[i], mesh.xyz[i+1], mesh.xyz[i+2]));
        }
        var near = Vertex(64, 32);
        var far = Vertex(192, 32);
        Assert.True(Math.Abs(near.Y / near.Z) > 5 * Math.Abs(far.Y / far.Z));
        // Away from the globe, both arcs should attenuate sunlight where they are drawn.
        foreach (var sector in new[] { 32, 224 })
            Assert.Equal(.26, body.SkyTransmission(Vertex(sector, 24)), 4);
        Assert.Equal(1, body.SkyTransmission(Vector3.Normalize(new Vector3(.28f, 0, 1))));
        var setting = planet.Body with { AngularDiameterDeg = 22.33, HourAngleDeg = 133 };
        Assert.NotNull(NearBodyRenderModel.Place(setting, 0, 0, 0, Sun));
        Assert.Null(NearBodyRenderModel.Place(setting with { HourAngleDeg = 144 }, 0, 0, 0, Sun));
    }

    [Fact]
    public void A_transparent_band_passes_light_and_dense_bands_filter_it_only_once()
    {
        var face = Disc.WithRing(Disc, .3, .49, .2, 1.25, 2.75, 0, .75, .2, 0)
            .WithRingProfile([255, 230, 200, 255, 210, 190, 170, 0, 255, 255, 255, 128]);
        var ring = face.Ring!;
        Assert.Equal(.25, ring.TransmissionAt(1.25), 6);
        Assert.Equal(1, ring.TransmissionAt(2));
        Assert.Equal(.625, ring.TransmissionAt(1.625), 6);
        Assert.Equal(1 - .75 * 128 / 255, ring.TransmissionAt(2.75), 6);
        Assert.InRange(ring.TransmissionAt(2, .12), .9, .999);
        var body = new NearBodyShadows(Planet(face));
        var origin = body.Surface(0, .5f);
        Vector3 Point(float r) => body.Center + body.Major * (body.Radius * r);
        Assert.Equal(1, body.SkyTransmission(Vector3.Normalize(Point(2))), 5);
        Assert.Equal(.625, body.RingTransmission(origin, Vector3.Normalize(Point(1.625f) - origin)), 5);
        var mesh = NearBodyMeshBuilder.BuildRing(Planet(face), 40, [body]);
        Assert.Equal(.5f, mesh.Uv[16 * 2], 6);
        Assert.InRange((int)mesh.Rgba[16 * 4 + 3], 190, 192);
    }

    [Fact]
    public void Ring_and_globe_cast_shadows_in_both_directions()
    {
        var giant = new NearBodyShadows(Planet(Ringed));
        var point = giant.Surface(0, .4f);
        Vector3 RayTo(float radius) =>
            Vector3.Normalize(giant.Center + radius * giant.Radius * giant.Major - point);
        Assert.Equal(.25, giant.RingTransmission(point, RayTo(1.6f)), 5);
        Assert.Equal(1, giant.RingTransmission(point, RayTo(2))); // division
        Assert.Equal(1, giant.RingTransmission(point, RayTo(1.1f)));
        Assert.Equal(1, giant.RingTransmission(point, -RayTo(1.6f)));
        var ringPoint = giant.Center + 1.6f * giant.Radius * giant.Major;
        Assert.Equal(0, giant.Sunlight(ringPoint, -giant.Major, [], true));
        Assert.Equal(1, giant.Sunlight(ringPoint, giant.Major, [], true));
    }

    [Fact]
    public void Sibling_casts_a_moving_shadow_and_enters_the_giants_umbra()
    {
        var planet = Planet(Disc);
        var body = new NearBodyShadows(planet);
        var near = new NearBodyShadows(Moon(.6, Forward));
        var far = new NearBodyShadows(Moon(1.4, Forward));
        var point = body.Surface(0, 0);
        Assert.Equal(0, body.Sunlight(point, -Vector3.UnitZ, [near], false));
        Assert.Equal(1, body.Sunlight(point, -Vector3.UnitZ, [far], false));
        Assert.Equal(0, far.Sunlight(far.Surface(0, 0), -Vector3.UnitZ, [body], false));
        Assert.Equal(1, far.Sunlight(far.Surface(0, 0), Vector3.UnitX, [body], false));

        var mesh = NearBodyMeshBuilder.Build([planet], 40, 1, casters: [body, near]);
        var middle = mesh.VerticesCount / 2;
        Assert.InRange((int)mesh.Rgba[middle * 4], 0, 16);
        Assert.Equal(255, mesh.Rgba[middle * 4 + 3]);
        Assert.True(mesh.Rgba[(middle + 12) * 4] > 190);
    }

    [Fact]
    public void Daytime_silhouette_still_blocks_the_solar_disc()
    {
        var transit = Moon(.7, Sun) with { IlluminatedFraction = 0 };
        var mesh = NearBodyMeshBuilder.Build([transit], 40, 1, daylight: 1);
        Assert.Equal(255, mesh.Rgba[4 * (mesh.VerticesCount / 2) + 3]);
        Assert.Equal(0, mesh.Rgba[3]);
    }

    [Fact]
    public void A_moon_in_front_of_a_ring_cuts_the_arc_but_a_moon_behind_does_not()
    {
        var planet = Planet(Ringed);
        var body = new NearBodyShadows(planet);
        var ray = Vector3.Normalize(Vector3.UnitZ + body.Major * (body.Radius * 1.5625f));
        byte[] Ring(double distance)
        {
            var moon = Moon(distance, new SkyDirection(ray.X, ray.Y, ray.Z));
            var mesh = NearBodyMeshBuilder.BuildRing(planet, 40, [body, new NearBodyShadows(moon)]);
            Assert.All(mesh.Indices.Take(mesh.IndicesCount), i => Assert.InRange(i, 0, mesh.VerticesCount - 1));
            return mesh.Rgba;
        }
        var front = Ring(.55);
        var behind = Ring(1.5);
        // First spoke, eight radial segments into the annulus.
        Assert.Equal(0, front[8 * 4 + 3]);
        Assert.InRange((int)behind[8 * 4 + 3], 190, 192);
        Assert.Equal(0, behind[(192 * 33 + 8) * 4 + 3]); // far arc behind globe
        Assert.True(behind[(64 * 33 + 8) * 4 + 3] > 0);
    }

    [Fact]
    public void Lighting_samples_partial_ring_and_sibling_eclipses_without_counting_the_hole()
    {
        var parent = Planet(Ringed).Body;
        var placed = NearBodyRenderModel.Place(parent, 0, 35, 0, Sun)!;
        var body = new NearBodyShadows(placed);
        var moon = parent with { Kind = NearBodyKind.Moon, Id = "moon", HourAngleDeg = 32, Face = Disc, AngularDiameterDeg = 1 };
        var source = new NearBodyLightSource(12, 0, 0, 1)
        {
            EclipseGeometry = new NearBodyCatalog(1, true, [parent, moon])
        };
        var globeOnly = source with { EclipseGeometry = null };
        double For(NearBodyLightSource light, double radius)
        {
            var ray = Vector3.Normalize(body.Center + (float)radius * body.Radius * body.Major);
            return NearBodyLightController.IlluminationFor(light, 35, 0, 0, 360, 24,
                new SkyDirection(ray.X, ray.Y, ray.Z)).SolarObscuration;
        }
        double At(double radius) => For(source, radius);
        Assert.Equal(1, At(0));
        // In the hole the ring adds nothing: what is left is the globe's own limb, which the eclipse
        // light spreads over the sun the game draws.
        Assert.Equal(For(globeOnly, 1.12), At(1.12), 6);
        Assert.InRange(At(1.6), .70, .76);
        Assert.Equal(0, At(2.7));
        var sight = NearBodyRenderModel.Place(moon, 0, 35, 0, Sun)!;
        Assert.Equal(1, NearBodyLightController.IlluminationFor(source, 35, 0, 0, 360, 24, sight.Direction).SolarObscuration);
    }
}
