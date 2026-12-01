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
- `main` only moves when the shard publishes: `git checkout main && git merge --ff-only dev`,
  so `main` always names a commit a shard has already pointed at.

## Committing from a shard

The module is committed and pushed **first**, the shard second:

1. In the submodule (`Projects/UOContent/Custom/PlayerBots`): commit on the module branch
   and `git push origin <branch>`.
2. In the shard: `git add Projects/UOContent/Custom/PlayerBots` (the submodule pointer)
   and commit on the shard's `dev`.

A shard commit must never point at a module commit that has not been pushed, or other
checkouts (the live shard) cannot fetch it.

## Publishing a shard

When a shard publishes (only when its user says "publish"; see the shard's `CLAUDE.md`):
merge module `dev` into `main` with `--ff-only` and push, then publish the shard. The live
checkout must run `git submodule sync && git submodule update --init --recursive` after
its `git pull`: a pull alone leaves the module at its old commit.
