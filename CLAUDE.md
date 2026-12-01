# modernuo-playerbots

Player-bot module for ModernUO. It has no project file of its own: it is compiled as part
of `UOContent.dll` from inside a ModernUO checkout, usually as the git submodule at
`Projects/UOContent/Custom/PlayerBots`. Build, run and test it from that shard, and follow
the shard's `CLAUDE.md` (code audit rules, dev/live rules) for everything in it.

## Structure rules

- `PlayerBots/` is the core and must build and run with no add-on present. It never names
  an add-on type; add-ons reach it only through `IBotAddon` / `BotAddons` and the public
  members of `BotBrain` and `BotManager`.
- Each add-on lives in its own `PlayerBots.<Name>/` folder, depends only on the core,
  registers from its own `Configure()`, and has a `playerBots.<name>.enabled` setting.
- No shard-specific values in code: every tunable is read from `modernuo.json`
  (`playerBots.*`, `playerBots.<addon>.*`) with a generic default, and is listed in
  `README.md`. Read settings with `ServerConfiguration.GetSetting` (never
  `GetOrUpdateSetting`, which writes defaults into the shard's config).
- Keep `README.md` in step: new settings, commands and add-ons go in its tables.

## Branch workflow

- `main` = stable (what live shards run). `dev` = tested work. `feature/<name>` = one
  branch per new feature, created from `dev`.
- **Never force-push, and never delete `main` or `dev`**, locally or on `origin`. Shards
  point at commits on these branches; rewriting them strands those pointers. If a force
  push ever seems necessary, stop and ask the user first.
- Work on a `feature/<name>` branch. Test it on the dev shard by checking that branch out
  in the shard's submodule, then merge it into `dev` (`--no-ff`) and delete the branch.
  Every merged feature branch adds a line under `## Unreleased` in `CHANGELOG.md` as part
  of its merge.
- `main` only moves when a shard publishes, and only by `git push origin origin/dev:main`
  (a fast-forward; see "Publishing a shard"), so `main` always names a released commit.

## Committing from a shard

The module is committed and pushed **first**, the shard second:

1. In the submodule (`Projects/UOContent/Custom/PlayerBots`): commit on the module branch
   and `git push origin <branch>`.
2. In the shard: `git add Projects/UOContent/Custom/PlayerBots` (the submodule pointer)
   and commit on the shard's `dev`.

A shard commit must never point at a module commit that has not been pushed, or other
checkouts (the live shard) cannot fetch it.

## Publishing a shard

Only when the shard's user says "publish" (see the shard's `CLAUDE.md`).

### Versions

Versions are `vMAJOR.MINOR.PATCH`:

- **PATCH**: fixes only.
- **MINOR**: new features, settings or commands; existing shards keep working unchanged.
- **MAJOR**: existing shards must change their config, or something was removed or renamed.

The version lives in `PlayerBots/BotVersion.cs` (`BotVersion.Version`), in the newest
version heading of `CHANGELOG.md`, and in the annotated tag `vX.Y.Z` on `main`. The server
logs `PlayerBots X.Y.Z loaded` at start-up and `[BotList` shows it.

### Release steps

1. **Propose the version.** From the `## Unreleased` entries, propose the next version
   number with the reason (fixes only / new features / breaking), and **wait for the user
   to confirm it** before going on.
2. **Release commit on `dev`.** Set `BotVersion.Version`, rename `## Unreleased` to
   `## vX.Y.Z (YYYY-MM-DD)`, add a fresh empty `## Unreleased` above it, commit as
   `Release vX.Y.Z`, and push `dev`. Update and commit the shard's submodule pointer as
   usual (module first, shard second).
3. **Check on the dev shard.** Rebuild and restart it (`restart-dev.sh`) and check its log
   shows `PlayerBots X.Y.Z loaded`.
4. **Move `main`.** Module: `git push origin origin/dev:main`. Shard: the same,
   `git push origin origin/dev:main`. Never check out `main` in the dev shard. Both pushes
   are fast-forwards; if one is rejected, stop and ask: never force it.
5. **Live.** Claude cannot see or control the live server: it runs in a separate container
   named `ModernUO`, built from the `/work/modernuo` checkout.
   1. Ask the user to `[save` in game and run `docker stop -t 60 ModernUO`, and wait for
      their confirmation that it has stopped.
   2. Back up live's saves: copy `/work/modernuo/Distribution/Saves` to
      `/work/modernuo/Distribution/Backups/Publish/vX.Y.Z-<timestamp>` (gitignored).
   3. In `/work/modernuo`: `git pull --ff-only origin main && git submodule sync &&
      git submodule update --init --recursive`. A pull alone leaves the module at its old
      commit. Check the PlayerBots patches are present (see the shard's `CLAUDE.md`).
   4. Build: `dotnet build Projects/Application/Application.csproj -c Release`.
   5. Ask the user to run `docker start ModernUO` and check the log for
      `PlayerBots X.Y.Z loaded`.
6. **Tag.** Only after the user confirms live is running the new version: create an
   annotated tag `vX.Y.Z` on module `main` whose message is that version's
   `CHANGELOG.md` entry, and push it (`git push origin vX.Y.Z`).

Never move, delete or re-push an existing tag. A mistake in a release gets a new PATCH
version, not a changed tag.
