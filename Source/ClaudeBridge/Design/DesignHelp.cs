namespace ClaudeBridge.Design
{
    public static class DesignHelp
    {
        public const string Text = @"BLUEPRINTER (design_*) REFERENCE

NOTHING IS PREMADE. No room types, themes or furniture lists are built in. You author them as data, using real defs found with design_catalog,
and save the useful ones with design_asset so they can be reused and edited.

WORKFLOW
 1 design_terrain find_site=true -> pick ground without rock/water. (design_terrain x,z,w,h shows a region.)
 2 design_catalog (role=bed / seat / workbench / light ..., query=cook ...) -> real defNames, sizes, what they do. kind=floors / stuff / structure for the rest.
 3 (optional) design_asset action=save kind=room name=bedroom data={rules, floor, door, ...}; kind=theme name=rustic data={...}
 4 design_create name=base design={...}  -> generates + validates + stores the design and a plan 'design:base'; read warnings and terrain_warnings.
 5 design_update name=base ops=[...] to edit (re-rolls nothing you did not touch). design_get shows the document.
 6 design_diff name=base (what would change on the map), then design_apply name=base.
 Altering something already built: design_capture name=x x z x2 z2 -> edit with design_update -> design_diff -> design_apply (replace_changes / replace_conflicts / remove_extra).

COORDINATES: design-local. x east, z north, (0,0) = bottom-left of the design area. map = anchor + local. Results quote map coordinates.

DESIGN DOCUMENT (JSON)
 {anchor:{x,z}, size:{w,h}, seed, layout_seed, connect:true,
  layout:{mode:'blob|strip|grid|scatter', shapes:'rect|any', corridor:{room object, strip mode}},
  paths:{mode:'tree|loop|hub|none', width:1|3|5, wander:0-100, road:false},
  theme:'savedName' | {wall:{def,stuff}, door:{def,stuff}, gate:{def,stuff}, furniture_stuff, floors:{default:def, <roomType>:def|[defs]}, path_floor},
  rooms:[ 'bedroom 5x5 x3 door=auto' | {type, template, name, w:'5..7', h:5, count, open, door, doors, rules, stuff, floor, shape, near, hub, path, map_zone:{type:'growing',plant:'Plant_Rice'}} ],
  zones:[ {id,name,type,kind:'rect|ellipse|triangle|poly|line|cells', box:[x0,z0,x1,z1] | pts | cells, rot, width, open, path, hub, floor, door, doors, rules, stuff, explicit_walls, map_zone} ],
  explicit:{items:[{def,stuff,x,z,rot}], doors:[{x,z,type,def,stuff}], walls:[{x,z,def,stuff}], floors:[{x,z,def}]} }
 'rooms' are specs the layout generator turns into 'zones'. Zones can also be given directly (exact shapes/positions); then no generation happens.
 A room's template (design_asset kind=room) supplies defaults for rules/floor/door/size; fields in the room override it.
 Polygon points are cell CORNERS: [[0,0],[5,0],[5,5],[0,5]] covers cells 0..4. Line points are cells.
 type is just a label (use it to key theme floors and 'link' door rules). open=true -> no walls (yard/farm/plaza). path=true -> a path. hub=true -> where auto paths gather.

FURNITURE RULES (zone.rules / room.rules; one per line; run top to bottom)
 DefName[|Alt*weight] tokens...   Sizes come from the game; a size token is ignored.
  wall:left|right|top|bottom|any   corner:tl|tr|bl|br|any   center   random   edge   grid:sx,sz   ring:a..b   pos:x,z (exact cell)
  around:Def  at:Def.front|back|north|south|east|west|any  beside:Def  near:Def dist=N  (Def may be Door)   away:Def:N (constraint)
  offset:dx,dz or lo..hi ranges   jitter=N   pos=mid|start|end|rand   n=K | lo..hi | each | all   density=p   chance=p   gap=N
  rot=h|v|rand   mirror=x|y|xy   quad=nw|ne|sw|se|n|s|e|w|c   xr=a..b yr=a..b   minwall=N maxwall=N notwall   minarea= maxarea= minw= minh=   stuff=Material
 Items get a front direction: against a wall they face away from it, seats around/at a target face it, workbench working sides are kept clear.
 You never set rotations: the compiler derives each item's rot from its def (working side, seat direction, bed head) and the facing above.

DOOR RULES (zone.doors; one per line)
 ext side=left|right|top|bottom|auto type=door|arch|gate|wide width=N n=K pos=mid|rand|start|end toward=path|<room type> away=<room type>
 link <room type>|#id|all type=.. width=.. n=..     nolink <room type>|all
 door/gate use the theme's door/gate defs; arch and wide are open gaps. Exterior doors face hand-drawn paths automatically.

OPS for design_update (design-local coordinates)
 set{path,value}  set_zone{zone,fields}  add_zone{zone}  remove_zone{zone}  move_zone{zone,dx,dz}  add_room{room}  set_rooms{rooms}  relayout  freeze
 add_item{def,stuff,x,z,rot}  remove_item{x,z|def}  move_item{x,z,dx,dz,rot}  replace_stuff{from,to,scope}  replace_def{from,to}  replace_floor{from,to}
 freeze bakes generated furniture/doors/walls/paths into explicit data so later edits cannot reshuffle them (do it before hand-editing a generated design).

TERRAIN: live from the map. Rooms are placed on buildable ground, paths avoid rock/water; anything that still lands on rock, deep or shallow water, marsh,
 fog or existing buildings is reported in terrain_warnings (farms also get soil fertility warnings). Walls cannot stand on water or marsh.
";
    }
}
