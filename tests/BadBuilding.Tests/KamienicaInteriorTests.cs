using System.Numerics;
using BadBuilding.Generation;
using BadBuilding.Interior;
using BadBuilding.Model;
using BadBuilding.Validation;

namespace BadBuilding.Tests;

/// <summary>The kamienica's interior (D49): a street-front tenement, its staircase, enfilade flats and shops.</summary>
public class KamienicaInteriorTests
{
    private static Ring Rect(float x0, float z0, float x1, float z1) => new([new(x0, z0), new(x1, z0), new(x1, z1), new(x0, z1)]);

    /// <summary>A tenement in a frontage: party walls both sides, the street to the south (z = 8), the front at z = 0.</summary>
    private static BuildingRequest Tenement(ulong seed, float w = 20, float d = 14, int levels = 5, bool? shops = null) => new()
    {
        Id = $"test:kam{seed}", Seed = seed, Outer = Rect(-w / 2, -d, w / 2, 0), Type = shops == true ? "commercial" : "apartments", Levels = levels,
        StartYear = 1905, ShopOnBuilding = shops == true,
        Neighbours = [Rect(-w / 2 - 20, -d, -w / 2, 0), Rect(w / 2, -d, w / 2 + 20, 0)],
        Streets = [new StreetLine([new(-60, 8), new(60, 8)])],
    };

    private static (Building B, Shell S, InteriorModel M) Make(BuildingRequest r)
    {
        var b = BuildingGenerator.Generate(r);
        Assert.Equal("kamienica", b.Plan!.Style);
        var s = Shell.Of(b);
        Assert.NotNull(s);
        var m = InteriorGenerator.Generate(s!, out var why);
        Assert.True(m != null, $"no interior: {why}");
        return (b, s!, m!);
    }

    private static bool IsStreetRoom(InteriorModel m, Room r) => r.Rects[0].Min.Y < m.Plan!.Sections[0].Box.V0 + 0.4f;

    [Fact]
    public void A_street_front_tenement_gets_a_staircase_and_flats_on_every_storey()
    {
        var (b, s, m) = Make(Tenement(2));
        Assert.Equal("kamienica", m.Plan!.Archetype);
        Assert.Equal(s.Levels, m.Rooms.Count(r => r.Kind == "stair"));
        for (int st = 1; st < s.Levels; st++)
            foreach (var kind in new[] { "hall", "living", "kitchen", "bathroom" })
                Assert.Contains(m.Rooms, r => r.Storey == st && r.Kind == kind);
        Assert.DoesNotContain(m.Report.Issues, i => i.Severity == Severity.Error);
        // tall rooms: the storeys are the kamienica's (3.5 m), the ceilings follow
        Assert.Equal(b.Plan!.StoreyHeight, m.StoreyHeight);
        Assert.True(m.StoreyHeight >= 3.4f);
        Assert.True(m.Furniture.Count > 50, $"furniture {m.Furniture.Count}");
    }

    [Fact]
    public void Street_rooms_form_an_enfilade_and_kitchens_and_bathrooms_face_the_yard()
    {
        var (_, _, m) = Make(Tenement(3, w: 23, d: 13.5f, levels: 4));
        var up = m.Rooms.Where(r => r.Storey == 2).ToList();
        // the living rooms and bedrooms on the street, the kitchens and bathrooms toward the yard
        Assert.All(up.Where(r => r.Kind == "living"), r => Assert.True(IsStreetRoom(m, r), $"{r.Id} not on the street"));
        Assert.All(up.Where(r => r.Kind is "kitchen" or "bathroom"), r => Assert.False(IsStreetRoom(m, r), $"{r.Id} on the street"));
        // an enfilade: a doorway straight from one street room to the next
        var street = up.Where(r => IsStreetRoom(m, r) && r.Kind is "living" or "bedroom").Select(r => r.Id).ToHashSet();
        Assert.Contains(m.Doors, d => street.Contains(d.From) && street.Contains(d.To));
    }

    [Fact]
    public void No_flat_is_entered_through_another_and_every_room_is_reached()
    {
        for (ulong seed = 0; seed < 6; seed++)
        {
            var (_, _, m) = Make(Tenement(seed, w: 14 + seed % 4 * 3, d: 11 + seed % 3 * 2.5f, levels: 3 + (int)(seed % 4)));
            Assert.DoesNotContain(m.Report.Issues, i => i.Code == "interior.unreachable");
            var byId = m.Rooms.ToDictionary(r => r.Id);
            foreach (var d in m.Doors)
            {
                var a = byId[d.From]; var b = byId[d.To];
                // within one flat (or shop), or from the staircase into one
                Assert.True(a.Flat == b.Flat || a.Kind == "stair" || b.Flat != null && a.Flat != null && (b.Flat.StartsWith(a.Flat + "/") || a.Flat.StartsWith(b.Flat + "/")),
                    $"{d.From} -> {d.To}");
            }
        }
    }

    [Fact]
    public void Shops_on_the_ground_floor_have_back_rooms_and_open_onto_the_street()
    {
        int shopsSeen = 0;
        for (ulong seed = 0; seed < 8; seed++)
        {
            var (_, s, m) = Make(Tenement(seed, shops: true));
            var shops = m.Rooms.Where(r => r.Kind == "shop").ToList();
            if (shops.Count == 0) continue;
            shopsSeen += shops.Count;
            Assert.All(shops, r => Assert.Equal(0, r.Storey));
            Assert.All(shops, r => Assert.Contains(m.Rooms, b => b.Kind == "backroom" && b.Flat == r.Flat || r.Rects[0].Max.Y - r.Rects[0].Min.Y > 8f));
            // the shop doors the plan uses are ways in, and their doorways are open: no wall in the physics there
            var used = m.Entrances.Where(e => s.ShopDoors.Contains(e)).ToList();
            Assert.NotEmpty(used);
            foreach (var e in used)
            {
                var inside = e.Position - e.Out * 0.15f + Vector3.UnitY * 1.2f;
                Assert.DoesNotContain(m.Colliders, c => Inside(c, inside));
                Assert.Equal("shop", m.RoomAt(e.Position - e.Out * 0.6f + Vector3.UnitY * 0.2f)?.Kind);
            }
            Assert.Contains(m.Furniture, f => f.Kind == "shop_counter");
        }
        Assert.True(shopsSeen >= 6, $"shops {shopsSeen}");
    }

    [Fact]
    public void Party_walls_stay_blind_and_no_wall_runs_into_a_window()
    {
        for (ulong seed = 0; seed < 6; seed++)
        {
            var (b, s, m) = Make(Tenement(seed, w: 17 + seed, d: 12 + seed % 3, levels: 4));
            // the facade made no openings in the party walls (D4); the interior's openings are all on the street and yard
            Assert.All(m.Apertures, a => Assert.True(a.AlongU, "an opening on a side wall"));
            var rep = InteriorGenerator.Check(s, m.ToAuthoredPlan());
            Assert.DoesNotContain(rep.Issues, i => i.Code == "plan.window_blocked");
            Assert.False(rep.HasErrors);
        }
    }

    [Fact]
    public void Its_plan_is_authorable_and_builds_back_the_same()
    {
        var (_, s, m) = Make(Tenement(5, shops: true));
        var p = AuthoredPlan.FromJson(m.ToAuthoredPlan().ToJson());
        Assert.Equal("kamienica", p.Archetype);
        var m2 = InteriorGenerator.Generate(s, p, out var why);
        Assert.True(m2 != null, why);
        Assert.Equal(m.Mesh.Positions, m2!.Mesh.Positions);
        Assert.Equal(m.Colliders, m2.Colliders);
        Assert.Equal(m.Doors, m2.Doors);
        Assert.Equal(m.Furniture.Count, m2.Furniture.Count);
        // and the same building plans the same way every time
        Assert.Equal(InteriorGenerator.Plan(s, out _)!.ToJson(), p.ToJson());
    }

    [Fact]
    public void Narrow_and_shallow_tenements_still_plan_and_what_cannot_says_why()
    {
        var (_, _, narrow) = Make(Tenement(1, w: 12, d: 10, levels: 3));
        Assert.Contains(narrow.Rooms, r => r.Kind == "stair");
        Assert.DoesNotContain(narrow.Report.Issues, i => i.Severity == Severity.Error);
        // a courtyard tenement (D52): its front house gets an interior, or, as here with the yard only 8 m behind the
        // street (too shallow for a front house with flats), none and why; the oficyny come later
        var court = Tenement(1, w: 26, d: 26) with { Holes = [Rect(-6, -20, 6, -8)] };
        var b = BuildingGenerator.Generate(court);
        var cs = Shell.Of(b);
        Assert.NotNull(cs);
        Assert.True(InteriorGenerator.Generate(cs!, out var cwhy) != null || !string.IsNullOrEmpty(cwhy));
        // too deep for one section (over 20 m with no yard): no interior, and why
        var deep = BuildingGenerator.Generate(Tenement(1, w: 16, d: 26));
        if (deep.Plan!.Style == "kamienica" && Shell.Of(deep) is { } ds)
        {
            Assert.Null(InteriorGenerator.Generate(ds, out var why));
            Assert.False(string.IsNullOrEmpty(why));
        }
    }

    private static bool Inside(Collider c, Vector3 p)
    {
        var d = p - c.Centre;
        var z = Vector3.Cross(c.AxisX, c.AxisY);
        return MathF.Abs(Vector3.Dot(d, c.AxisX)) < c.Half.X && MathF.Abs(Vector3.Dot(d, c.AxisY)) < c.Half.Y && MathF.Abs(Vector3.Dot(d, z)) < c.Half.Z;
    }

    /// <summary>A courtyard tenement (D52): 28 x 30 m round an 18 x 11 m yard, between neighbours, the street to the south.</summary>
    private static BuildingRequest Courtyard(ulong seed) => new()
    {
        Id = $"test:yard{seed}", Seed = seed, Outer = Rect(-14, -30, 14, 0), Holes = [Rect(-9, -24, 9, -13)], Type = "apartments", Levels = 5,
        StartYear = 1905, Neighbours = [Rect(-34, -30, -14, 0), Rect(14, -30, 34, 0)], Streets = [new StreetLine([new(-60, 8), new(60, 8)])],
    };

    [Theory]
    [InlineData(1UL)]
    [InlineData(2UL)]
    [InlineData(3UL)]
    public void A_courtyard_tenements_front_house_gets_its_interior_round_the_brama(ulong seed)
    {
        var (b, s, m) = Make(Courtyard(seed));
        Assert.DoesNotContain(m.Report.Issues, i => i.Severity == Severity.Error);
        Assert.Single(s.Yards);
        var pw = Assert.Single(s.Passages);
        // the front house only: the section ends at the yard
        var box = Assert.Single(m.Plan!.Sections).Box;
        Assert.Equal(13f, box.V1 - box.V0, 1);
        // the passage is clear on the ground floor: no room stands in it, and upstairs rooms run over it
        var (pu, _) = m.Frame.Local(new Vector2(pw.Street.X, pw.Street.Z));
        bool Over(Room r) => r.Rects.Any(q => q.Min.X < pu + pw.Width / 2 - 0.05f && q.Max.X > pu - pw.Width / 2 + 0.05f);
        Assert.DoesNotContain(m.Rooms, r => r.Storey == 0 && Over(r));
        Assert.Contains(m.Rooms, r => r.Storey == 2 && Over(r));
        // and it's open at both ends: no physics across it on the ground floor
        var streetEnd = new Vector3(pw.Street.X, m.Floor + 1, pw.Street.Z) - new Vector3(m.Frame.In.X, 0, m.Frame.In.Y) * 0.15f;
        Assert.DoesNotContain(m.Colliders, c => Inside(c, streetEnd));
        // nor under it: its floor is the street's, not the ground floor's slab (a step you couldn't walk up)
        var under = new Vector3(pw.Street.X, m.Floor - 0.1f, pw.Street.Z) + new Vector3(m.Frame.In.X, 0, m.Frame.In.Y) * 3f;
        Assert.DoesNotContain(m.Colliders, c => Inside(c, under));
        // flats upstairs, as in a street-front tenement
        Assert.Contains(m.Rooms, r => r.Storey == 2 && r.Kind == "kitchen");
    }

    [Fact]
    public void Other_courtyard_buildings_still_get_no_interior()
    {
        var r = Courtyard(1) with { Id = "test:yardblock", Type = "apartments", StartYear = 1975 };
        var b = BuildingGenerator.Generate(r);
        if (b.Plan!.Style != "kamienica") Assert.Null(Shell.Of(b));
    }
}
