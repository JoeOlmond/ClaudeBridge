---
name: macros
description: Saving routines as macros that run inside the bridge (macro_* tools) instead of retyping the same calls; steps, variables, conditions, loops and triggers.
order: 3
---

# Macros

A macro is a saved list of steps that the bridge runs on its own thread. Each step is a bridge tool call, or one of `set`, `if`, `repeat`, `while`, `foreach`, `wait_hours`, `wait_seconds`, `log`, `run` or `stop`. Every call goes through the normal checks and the AI log. Macros survive restarts.

Tools: `macro_list`, `macro_get`, `macro_save`, `macro_run`, `macro_status`, `macro_stop`, `macro_delete`, `macro_trigger`.

## When to make one

Make a macro for any sequence you have done, or expect to do, more than twice. Examples:

- a wake-up summary
- a fire scan
- a daily check (is the cook cooking? days of food? idle pawns?)
- stabilising a downed colonist
- mass priority changes
- the setup steps of a new colony

One `macro_run` replaces a dozen calls.

## How

1. `macro_list` first. Reuse or extend what exists.
2. Run the underlying tools once by hand and read the real output shape before referring to fields in it.
3. `macro_save name=... description=... params=[...] steps=[...]`. Saving checks tool names and structure; fix every listed problem.
4. `macro_run name=... args={...} wait_seconds=30` for short macros. For longer ones, follow with `macro_status wait_seconds=40`.

## Steps

```json
{"call": "find_things", "args": {"kind": "fires"}, "save": "fires"}
{"if": {"var": "fires.total", "op": ">", "value": 0}, "then": [ ... ]}
{"wait_hours": 6, "speed": "ultrafast"}
{"stop": true, "value": "summary text"}
```

- Write `$name` or `${a.b.0}` in args. A whole-string `$x` keeps its type.
- The `stop` value is the macro's result.
- Use the `run` step to call another macro.

## Triggers

- `macro_trigger name=... every_hours=N` sets up a standing check-in.
- `macro_trigger name=... on_important_event=true` sets up an emergency response.
- A trigger that errors disables itself.
- `macro_stop all=true disable_triggers=true` is the kill switch. Use it before changing a macro that a trigger runs.

## Limits

- Macros cannot call `macro_save`, `macro_delete`, `macro_trigger`, `macro_run` or `quit_game`.
- At most 5000 steps, 3000 calls, and 3 macros running at once.

## Suggested first macros

- `wake_summary`: `check_colony`, `food_forecast`, `blueprint_status`, each colonist's job, a forbidden-item sweep and a chunk haul order. Returns one compact string.
- `fire_watch`: `find_things kind=fires`; returns the cells if there are any.
- `settle_run` (arg `hours`): wait that long at ultrafast, then run `wake_summary`.
