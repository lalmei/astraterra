# AstraTerra

![astraterra](modicon.png)

AstraTerra replaces Vintage Story's night sky with a catalog of 5,044 stars, 50 deep-sky objects, five planets, nine annual meteor showers, and four returning comets. The sky turns with the hour, changes with the season, tilts as you travel north or south, and keeps a local hour that depends on how far east or west you have walked. This preview targets Vintage Story 1.23.0-pre.5. For Vintage Story 1.22.2 through 1.22.8, use AstraTerra 0.15.0.

The instruments are the actual game. Mark a year of sunrises on a Sky Disc. Measure a light above the horizon with a Sextant, write the reading down, and work out what moved. Draw constellations into a book through a telescope. Cut an astrolabe plate for your latitude and use your own records to plan another observation.

> AstraTerra is still alpha. Some models, recipes, and bits of UI are placeholders. If a borrowed asset is missing from [the third-party notices](THIRD_PARTY_NOTICES.md), please open an issue so we can fix it.

## Recent releases

**v0.10** — Somebody else's sky disc turns up in panned bony soil, finished, scribed at a latitude
that is not yours. Discs stand five to a mold rack. The moon is read at the observer's own instant,
so its position and phase follow the local hour rather than the world's, and the star field takes a
longitude only while the sun has one.

**v0.9** — World X acts as longitude: travel east or west and the sun, daylight, and star field
shift together. The server still keeps one universal clock, and `DisplayedClockTime` chooses whether
the character panel and instruments show `local` solar time, `universal` time, or whole-hour `zones`.
Set `LongitudeAwareSun` to `false` in `ModConfig/astraterra.json` for Vintage Story's single time
zone. The moon can use AstraTerra pixel art, photographic textures, or Vintage Story's original disc.

## The sky

![AstraTerra's magnitude-scaled stars over a Vintage Story landscape](docs/screenshots/starfiel.png)

The catalog is generated from HYG v4.2, with required figure stars retained past the usual magnitude cutoff. Apparent magnitude controls their brightness and size. Fifty Stellarium deep-sky plates appear as faint smudges until a telescope resolves them. The Milky Way sits behind the catalog.

Mercury, Venus, Mars, Jupiter, and Saturn move on Keplerian orbits. Nine meteor showers return at fixed parts of the world year. Four comets have their own apparition schedules and tails that point away from the sun. Miss Halley's first pass and the next one is in world year 78. Plan accordingly.

## Instruments

### Sky Disc

Form a clay disc and fire it, or craft one from copper or bronze. Under open sky at sunrise or sunset, sneak and hold right click to scratch the sun's place on the horizon. Keep marking until the band reaches an edge and turns back. The finished band gives the year length, latitude, east or west, and the next solstice.

Right click reads the disc. Scroll turns it. Sneak-right-click the ground to set it down, a wall to hang it there like a painting, or stand five in a mold rack. Clay uses five-degree notches. Metal uses two-and-a-half-degree notches. The first mark binds the disc to that latitude.

Hold the disc up at night and left-drag between stars to cut one connected constellation. Raw clay takes the figure before firing. A fired clay disc will not.

Nothing is cut into a disc without loose flint or a knife somewhere in the hotbar — marks and figures alike.

Pan bony soil long enough and a finished bronze disc may come up: a whole year of somebody else's sunrises and one constellation, scribed at a latitude that is not yours. It refuses your marks until you carry it to the latitude it was made at.

### Telescope and constellation book

![The Brass Telescope scoped view with a recorded constellation](docs/screenshots/create_constellation.png)

Hold right click to use the scope. Scroll changes zoom. Middle click cycles **Observe**, **Create Constellation**, **Inspect Constellation**, and **Remove Segment**. Drawing or editing needs a writable book in the left hand plus ink and quill in the inventory. The lines and names live in that book, so another player can use it.

Planets become discs under magnification. Mars changes apparent size, Saturn has rings, and Jupiter's four Galilean moons move independently. Five of Saturn's moons are also modeled. A moon hidden behind its planet disappears until it comes out the other side.

### Sextant

![Sextant sighting with the azimuthal grid](docs/screenshots/sextant_azimuthal_grid.png)

Hold right click for a split view: straight ahead on the left, up the index mirror on the right. Put the sun, moon, a star, a planet, a comet, or a near body supplied by another mod just right of the middle, then hold left click and pull down until it sits on the horizon line. Scroll for fine adjustment. The readout gives altitude above the horizon. Ctrl + middle click swings in a shade glass. Middle click cycles the equatorial and horizontal grids.

Sneak while the body is on the line to write the observation into a book in the left hand. Ink and quill are required. The entry records the angle, bearing, brightness, position, and time, but not the identity of the target. `.stars sightings` groups repeated observations. `.stars classify <set> star|wanderer|comet [name]` records your conclusion.

### Calibrated Astrolabe

![Calibrated Astrolabe readout](docs/screenshots/astrolabe.png)

Recover a ruined astrolabe and fit it with a brass plate. After dusk, stand under open sky and sneak-hold right click to cut the plate for that latitude. Travel far enough and it asks to be recut.

With a written book in the left hand, hold right click to plan an observation. Middle click changes target. Scroll moves the forecast by an hour. Sneak-scroll moves it by seven days. The readout gives direction, altitude, rising or setting, and next transit. It also says what the answer rests on: your sightings, the stars in a recorded figure, or the comet almanac.

### Lie down

![The seraph lying on its back in a meadow](docs/screenshots/stargazing.png)

Press **Z** to lie on your back. Move, jump, or press **Z** again to stand. The binding is remappable under **Controls > Lie down**, and the instruments still work while you are on the ground.

## Pictures and other worlds

Pixel art is the default for planets and the moon. Use `.stars solar-system photo` for photographic planet textures. Use `.stars moon pixel|photo|vanilla` for the moon. These settings change pictures, not positions, phases, or orbits.

Another mod can replace any of AstraTerra's catalogs — the stars, the planets, the comets, the meteor showers — and add near bodies, which are the parent planet and sibling moons of a world that is itself a moon. They are shaded from the real sun direction and are valid Sextant targets. [AstraExtera](https://github.com/lalmei/astraextera) uses that API; [Extending AstraTerra](docs/dev/extending.md) documents it.

## Useful settings

- `.stars calendar full|clock|none` controls how much of Vintage Story's date and hour appears in the character panel. Hide the date if the Sky Disc should earn its keep.
- `.stars starfield astraterra|both|vanilla` selects the catalog sky, both skies for comparison, or Vintage Story's cubemap.
- `.stars sky-grid none|horizontal|equatorial|both` controls the coordinate grid.
- `.stars solar-system pixel|photo` changes planet art.
- `.stars moon pixel|photo|vanilla` changes moon art.
- `.stars render stars|constellations|deepsky|meteors|comets|milkyway|all on|off` toggles individual render paths.

See the [command reference](docs/player/commands.md) for constellation, sighting, admin, and diagnostic commands, and the [configuration reference](docs/player/configuration.md) for the settings that have no command — including `MilkyWayBrightness`, which switches the band off at zero.

## How we test

Every change goes through tests for the astronomy math, catalogs, instruments, and saved data. CI builds against Vintage Story 1.23.0-pre.5, packages the same ZIP players install, and builds the docs. Before a release, we deploy that ZIP and work through the in-game checklist after a full restart. The tests catch logic errors. They cannot tell us whether a telescope, moon, animation, or item model actually looks right.

That is why I also test each release manually on a 24 GB M3 MacBook Air with a mostly vanilla-plus set of mods I regularly use: Carry On, Butchering, Better Ruins, Blood Trail, QP Chisel, Buzzwords, Terra Pretty, Watershed, D.E.A.D., Farseer, Footsteps, Food Shelves, Hydrate or Diedrate, RealSmoke, Place On Slabs, Terrain Slabs, Tankards, Vanilla More Molds, Waterfall, and others.

I wish Vintage Story offered an easier way to automate this kind of compatibility testing. If the developers provide one, I intend to add it to this process.

## Docs and development

- [Player Guide](docs/player/guide.md)
- [Command Reference](docs/player/commands.md)
- [Configuration Reference](docs/player/configuration.md)
- [Developer Guide](docs/dev/index.md)
- [Extending AstraTerra](docs/dev/extending.md) — replacing a catalog from another mod
- [Issue tracker](https://github.com/lalmei/astraterra/issues)

Build and test:

```bash
make test
make build
make package
make docs-build
```

For an in-game smoke test, run `make deploy`, enable AstraTerra, and follow [Manual Verification](docs/dev/manual-verification.md).

Models, code, documentation, translations, and screenshots are welcome. Rough edges are tracked in the issue list rather than repeated here.

## License

AstraTerra is licensed under the [GNU Affero General Public License, version 3 only](LICENSE) (`AGPL-3.0-only`). Third-party assets retain the licenses and attribution listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Attribution

Inspired by Minecraft's [Spyglass Astronomy](https://github.com/Nettakrim/Spyglass-Astronomy/tree/Main).

The Brass Telescope model is adapted from Fuami's MIT-licensed [Spyglass](https://mods.vintagestory.at/spyglass) mod. Modern IAU constellation lines and selected deep-sky assets come from [Stellarium](https://github.com/stellarium/stellarium). The Milky Way is NASA Goddard Scientific Visualization Studio's public-domain [Deep Star Maps 2020](https://svs.gsfc.nasa.gov/4851), built from ESA/Gaia/DPAC Gaia DR2 data. The Sextant model transforms and recipe are adapted from the Realistic Surveying package. Full licenses and asset notes are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Thanks to LadyLioness of [AdAstra](https://mods.vintagestory.at/show/mod/47577), and to Rythillian, Bin, Fey_Shadow, nuwabi, itsDuskie, Dannyftm, ffish, pollo_frito_22, and LaurieIAU for testing and arguing with the sky.
