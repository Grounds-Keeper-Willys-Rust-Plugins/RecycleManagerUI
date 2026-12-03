# RecycleManagerUI
Admin UI for the RecycleManager for Rust Mode from https://github.com/WheteThunger/RecycleManager

Open it with `/recyclemanagerui` (needs `recyclemanager.admin`). Edits are staged until **Save and apply**, which writes `RecycleManager.json` and reloads Recycle Manager.

## Commands

Both need the `recyclemanager.admin` permission.

- `/recyclemanagerui` (chat) or `recyclemanagerui` (F1 console) -- opens the window.
- `recyclemanagerui open` / `recyclemanagerui close` -- open or close it from the console or a key bind.
- `recyclemanagerui tab <General|Overrides|Speed|Stages|Multipliers>` -- switches tab while the window is open.
- The other `recyclemanagerui ...` sub-commands are what the window's buttons send (for example `stagemigrate` is **Move into table**). They are not meant to be typed.
- Related, in Recycle Manager 2.3.0: `recyclemanager.stages` (server console or admin) prints the time, efficiency and "can run" in effect for every recycler type at every grid stage.

## Tabs

- **General** -- the in-recycler Admin button, and a summary of the config.
- **Overrides** -- items that cannot be recycled, or that give custom output.
- **Speed** -- speed modifiers: permission multipliers (e.g. `recyclemanager.speed.fast`) and per-item time multipliers. They multiply the seconds set on the Grid stages tab.
- **Grid stages** (0.4.0, needs Recycle Manager 2.3.0) -- one column each for yellow, green and red recyclers, one row per power grid stage (0-4):
  - **Can run**: click to cycle `vanilla` -> `Yes` -> `No`. `Yes` lets a red recycler run below stage 4.
  - **Seconds** and **Efficiency**: leave blank for vanilla; the grey line under each box shows the vanilla value. Efficiency accepts `0.6` or `60%`.
  - This is the only place for per-recycler time and efficiency. Older configs that set them on the Speed / Efficiency tabs get a **Move into table** button here, which copies those values into blank cells and switches the table on.
  - **X** clears a row. The row for the grid stage the server is at now is highlighted.
  - The two switches at the top turn the stage table and the players' rates banner on or off.
- **Multipliers** -- stack percent per cycle and output multipliers.

## Versions

- **0.4.0** -- Grid stages tab, which replaces the Efficiency tab and the per-recycler rows of the Speed tab (`tab Efficiency` no longer exists). The config path on the General tab follows Oxide or Carbon. The mouse pointer no longer jumps to the centre of the screen on every click (the cursor is held by its own element for as long as the window is open).
- **0.3.2** -- Builds against Rust 2636's FileStorage API.
