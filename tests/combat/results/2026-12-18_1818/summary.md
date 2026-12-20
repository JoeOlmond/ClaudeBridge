# Combat AI test run 2026-12-18_1818 (bridge 0.15.1)

| Scenario | Result | Game s | Postures | Ours | Enemies | Worst ms | Failed checks |
|---|---|---|---|---|---|---|---|
| lone_melee | **FAIL** | 101.4 | watching>defend | dead 0, down 0 | dead 1, down 0, fled 0, left 0 | 30.24 | no round over 25 ms (game never stalls) |
| small_ranged | **FAIL** | 240.2 | watching>fallback>shelter | dead 0, down 1 | dead 1, down 0, fled 0, left 4 | 28.6 | no round over 25 ms (game never stalls); holds a defensive posture or assaults; raid broken; few no-shot searches |
| big_ranged | **FAIL** | 302.4 | shelter>watching>defend | dead 0, down 0 | dead 2, down 1, fled 13, left 0 | 35.31 | no round over 25 ms (game never stalls); worst round within 8 ms |
| melee_rush | **FAIL** | 243.9 | watching>shelter | dead 0, down 0 | dead 1, down 1, fled 17, left 0 | 45.11 | no round over 25 ms (game never stalls) |
| manhunters | **FAIL** | 245.6 | shelter>watching | dead 0, down 0 | dead 0, down 1, fled 10, left 6 | 42.31 | no round over 25 ms (game never stalls) |
| mechs | **FAIL** | 135.1 | shelter | dead 1, down 3 | dead 1, down 1, fled 10, left 4 | 35.35 | The underlying connection was closed: An unexpected error occurred on a receive. |
| rescue | **FAIL** |  |  | dead , down  | dead , down , fled , left  |  | Unable to connect to the remote server |
| retreat | **FAIL** |  |  | dead , down  | dead , down , fled , left  |  | Unable to connect to the remote server |
| pickup | **FAIL** |  |  | dead , down  | dead , down , fled , left  |  | Unable to connect to the remote server |
| siege | **FAIL** |  |  | dead , down  | dead , down , fled , left  |  | Unable to connect to the remote server |
| real_raid | **FAIL** |  |  | dead , down  | dead , down , fled , left  |  | Unable to connect to the remote server |
| objective | **FAIL** |  |  | dead , down  | dead , down , fled , left  |  | Unable to connect to the remote server |
| override | **FAIL** |  |  | dead , down  | dead , down , fled , left  |  | Unable to connect to the remote server |
| aggressive | **FAIL** |  |  | dead , down  | dead , down , fled , left  |  | Unable to connect to the remote server |
| cautious | **FAIL** |  |  | dead , down  | dead , down , fled , left  |  | Unable to connect to the remote server |
| manual_mode | **FAIL** |  |  | dead , down  | dead , down , fled , left  |  | Unable to connect to the remote server |
