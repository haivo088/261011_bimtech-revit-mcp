import { z } from "zod";
import { defineTool, readOnly } from "./define.js";
import { elementId } from "./schemas.js";

// CAD-to-structure workflow. Each element kind follows the same steps:
//   list_cad_sources → scan_cad_<kind> (layers) → scan_cad_<kind> (groups, scanId) → propose_<kind>
//   → the user reviews the plan in Revit → commit_plan. Beams need no scan: propose_beams reads the CAD itself.
// Geometry stays in the add-in; tools exchange scanId/planId and summaries only.

const regionMm = z.object({
  minX: z.number(), minY: z.number(), maxX: z.number(), maxY: z.number(),
}).describe("Optional plan rectangle in millimeters (model coordinates); only outlines whose center lies inside are kept.");

const viewId = elementId.optional()
  .describe("Plan view showing the CAD. Defaults to the CAD's own view if it is view-specific, else the active view.");
const layerList = (what: string) => z.array(z.string().min(1).max(255)).max(50).optional()
  .describe(`CAD layer names holding ${what}, exactly as returned by the first call.`);
const typeMap = (example: string) => z.record(z.string(), elementId).optional()
  .describe(`Type to use per group key, e.g. {"${example}": "12345"}. Overrides automatic matching.`);
// Walls and columns also take "new": that group gets a new company type even when an existing type has its size.
const typeMapOrNew = (example: string, newType: string) =>
  z.record(z.string(), z.union([elementId, z.literal("new")])).optional()
    .describe(`Type to use per group key: an existing type ID, or "new" for ${newType}, e.g. {"${example}": "12345",`
      + ` "${example}b": "new"}. Overrides automatic matching.`);

export const listCadSources = defineTool({
  name: "list_cad_sources",
  method: "list_cad_sources",
  title: "List CAD sources",
  description:
    "List CAD imports and links in the open model with their IDs, and whether the active view is a plan."
    + " Start here before scanning a CAD drawing.",
  inputSchema: {},
  annotations: readOnly,
});

// Saves a plan file and opens the review window, but never changes the model.
const propose = { readOnlyHint: true, destructiveHint: false, idempotentHint: false };

export const suggestLevelsFromFolder = defineTool({
  name: "suggest_levels_from_folder",
  method: "suggest_levels_from_folder",
  title: "Suggest storeys from DWG file names",
  description:
    "Read the DWG file names in a folder and propose the storey table for propose_levels: storey name and elevation"
    + " read from names like \"KC-03 MB TANG 2 (+3.600).dwg\" (Tầng N, Hầm N, Móng, Tầng trệt, Tầng lửng, Mái, Tum;"
    + " elevations in metres such as +3.600, -1,500, COS 7.20), bottom to top. Sections, details and rebar layouts are"
    + " listed apart. Nothing is guessed: missing names or elevations stay null, and warnings flag storeys with several"
    + " files or unusual storey heights. Confirm the table with the user before propose_levels. Changes nothing.",
  inputSchema: {
    folder: z.string().min(3).max(1024).describe("Absolute path of the folder with the structural plan DWGs."),
    recursive: z.boolean().optional().describe("Also look in subfolders (default false)."),
  },
  annotations: readOnly,
});

export const proposeLevels = defineTool({
  name: "propose_levels",
  method: "propose_levels",
  title: "Propose levels with their CAD",
  description:
    "Plan setting up storeys, without changing the model. Each storey becomes one review item that creates the level,"
    + " reuses one with the same name and elevation, or renames the one level of another name at that elevation (such"
    + " as the template's \"Level 1\") instead of duplicating it; then its structural plan \"KC - <name>\" and imports or"
    + " links that storey's DWG into the plan at the origin. Problems (forbidden characters, missing file, level at"
    + " another elevation, two storeys at one elevation) become Blocked items; unusual storey heights are flagged."
    + " Levels nobody uses get a delete item that starts rejected. When the model has grids, the last item X1 makes"
    + " every grid span every level and every level span the grids. Use suggest_levels_from_folder to build the table"
    + " from DWG file names. Opens the review window in Revit and returns a planId at once; ask the user to review in"
    + " Revit, then get_plan_status and commit_plan. After the commit check each item's cadWarning (wrong DWG unit),"
    + " then list_cad_sources and propose_grids to build grids and align the CAD.",
  inputSchema: {
    levels: z.array(z.object({
      name: z.string().min(1).max(255).describe("Level name, e.g. \"Tầng 2\"."),
      elevationMm: z.number().min(-100000).max(1000000).describe("Elevation in millimeters."),
      cadFile: z.string().min(1).max(1024).regex(/\.dwg$/i).optional()
        .describe("Full path of the storey's structural plan DWG. Omit to create only the level and plan."),
      mode: z.enum(["import", "link"]).optional().describe("Import (default) or link the DWG."),
      cadUnit: z.enum(["mm", "cm", "m", "auto"]).optional()
        .describe("Unit the DWG is drawn in (default mm); auto reads it from the file."),
    })).min(1).max(100).describe("Storeys to set up."),
    viewTemplate: z.string().min(1).max(255).optional()
      .describe("Name of a structural plan view template to apply to the new plans."),
    scale: z.number().int().min(1).max(10000).optional().describe("Scale of the new plans, e.g. 100 for 1:100."),
    proposeLevelCleanup: z.boolean().optional()
      .describe("Offer to delete levels nobody uses, as items that start rejected (default true)."),
    gridMarginMm: z.number().min(0).max(50000).optional()
      .describe("The last item X1 makes every grid run from the lowest level minus this to the highest level plus this (default 1000)."),
    levelMarginMm: z.number().min(0).max(50000).optional()
      .describe("X1 makes every level run past the outer grids by this in the elevations (default 2000)."),
  },
  annotations: propose,
  timeoutMs: 60000,
});

export const proposeGrids = defineTool({
  name: "propose_grids",
  method: "propose_grids",
  title: "Propose grids from CAD",
  description:
    "Plan grids read from one CAD drawing, without changing the model. Grid lines are found by their line pattern"
    + " (center / dash-dot) first, then circles with a name at their ends (grid bubbles), then a layer name with GRID,"
    + " TRUC/TRỤC or AXIS; or pass gridLayer. Names come from the texts in the bubbles, read from the DWG file (dwgPath for an import; a link's file is found),"
    + " else 1, 2, 3... (vertical, left to right) and A, B, C... (horizontal, bottom up). Each bay is snapped to"
    + " snapModuleMm when within snapToleranceMm (5998.7 → 6000) and grids are laid out from the first axis, which"
    + " sits on the Project Base Point. This CAD and every CAD in alignCadIds (usually the other storeys' CAD) is moved"
    + " by its own vector, found by matching its axes to this grid; where that fails it uses this CAD's vector and says"
    + " so. Skewed grids are reported, not built. Grids and moved CAD are pinned unless pin is false. One review item"
    + " per grid and per CAD move; names already in the model are Blocked. A line without a name among named grids (likely a slab edge) is named after its nearest grid, A', and starts rejected; grid 1-A is the first named grid. The last item X1 fits datums: every grid spans every level and every level spans the grids. Opens the review window in Revit and returns"
    + " a planId at once; then get_plan_status and commit_plan.",
  inputSchema: {
    cadId: elementId.describe("CAD import or link with the grid lines, from list_cad_sources."),
    viewId,
    alignCadIds: z.array(elementId).max(200).optional()
      .describe("Other CAD imports or links to move onto the grid, e.g. every storey's CAD."),
    gridLayer: z.string().min(1).max(255).optional()
      .describe("CAD layer holding the grid lines, when automatic detection picks the wrong one."),
    dwgPath: z.string().min(1).max(1024).optional()
      .describe("Full path of the CAD's DWG file, for an imported CAD (a link's file is found): grid names are read from the texts in the file's bubbles, which Revit does not expose. Without it an import's grids are numbered."),
    snapModuleMm: z.number().min(0).max(1000).optional()
      .describe("Bays are snapped to multiples of this (default 50). 0 only rounds to whole mm."),
    snapToleranceMm: z.number().min(0).max(100).optional()
      .describe("Largest drawing error snapped away (default 10); bays further off keep their measured size."),
    pin: z.boolean().optional().describe("Pin the new grids and moved CAD (default true)."),
    gridMarginMm: z.number().min(0).max(50000).optional()
      .describe("The last item X1 makes every grid run from the lowest level minus this to the highest level plus this (default 1000)."),
    levelMarginMm: z.number().min(0).max(50000).optional()
      .describe("X1 makes every level run past the outer grids by this in the elevations (default 2000)."),
  },
  annotations: propose,
  timeoutMs: 120000,
});

export const proposeGridsFromData = defineTool({
  name: "propose_grids_from_data",
  method: "propose_grids_from_data",
  title: "Propose grids from clean data",
  description:
    "Plan grids from a clean grid data file (schema grid/1.0, <name>_grid.json made by the CAD extraction pipeline),"
    + " without changing the model and without any CAD import: names, positions, bubble ends and CAD handles come from"
    + " the file, which was already checked (dimensions, name sequence, unit). The data's origin (e.g. A-1) sits on the"
    + " Project Base Point. One review item per grid, same as propose_grids; names already in the model, duplicate or"
    + " missing names are Blocked. The plan file keeps each grid's CAD handle and source hash (Revit grids have no Comments). Files with"
    + " another schema version, a unit other than mm or a rotated grid system are refused. The last item X1 fits"
    + " datums like propose_grids. Tell the user the file's dataIssues. Opens the review window in Revit and returns a"
    + " planId at once; then wait_for_plan or get_plan_status and commit_plan.",
  inputSchema: {
    dataPath: z.string().min(1).max(1024).regex(/\.json$/i)
      .describe("Full path of the grid/1.0 file, e.g. D:\\Project\\3_output\\MB_KC_Tang2_grid.json."),
    pin: z.boolean().optional().describe("Pin the new grids (default true)."),
    gridMarginMm: z.number().min(0).max(50000).optional()
      .describe("The last item X1 makes every grid run from the lowest level minus this to the highest level plus this (default 1000)."),
    levelMarginMm: z.number().min(0).max(50000).optional()
      .describe("X1 makes every level run past the outer grids by this in the elevations (default 2000)."),
  },
  annotations: propose,
  timeoutMs: 60000,
});

export const proposeColumnsFromData = defineTool({
  name: "propose_columns_from_data",
  method: "propose_columns_from_data",
  title: "Propose columns from clean data",
  description:
    "Plan structural columns from a clean column data file (schema column/1.x, <name>_column.json made by the CAD"
    + " extraction pipeline), without changing the model and without any CAD import or scan. Positions are from the"
    + " data's grid origin (e.g. A-1), which must sit on the Project Base Point as propose_grids_from_data built it: the"
    + " command checks that the model's origin grids are there and flags every group if not. One review item per column"
    + " type (b x h, e.g. C350x1400); planted columns get their own item, hidden columns are not built, columns already in"
    + " the model are skipped. Levels: baseLevelId / topLevelId, else the file's meta.level (top \"next\" = next level up)."
    + " Type per type name: 'types' entry, else the type the storey below used for the same member names (BTC-TenCauKien)"
    + " when its size matches, else an existing type with matching b/h (a square family with only b, e.g."
    + " M_Concrete-Square-Column, counts when b = h), else a b x h type in templateFamilyId or"
    + " the company family BTC-CotCN_BeTong (load_default_family kind=column), else Blocked. Round columns (column/1.1"
    + " shape \"round\", diameter d): 'types' entry, else the storey below's round type, else an existing round type of"
    + " that diameter (b = diameter, no h),"
    + " else a D<d> type in templateRoundFamilyId or BTC-CotTron_BeTong (load_default_family kind=round_column), else"
    + " Blocked. Small CAD noise is accepted: rotations within 0.01 deg of 0/90 count as 0/90, sizes within 1 mm of the"
    + " design size (types table, else the type name C300x600 / D1300) take the design size; 'adjustments' gives the"
    + " largest change. Member names (column/1.1 name, e.g. C2) are written to the project parameter BTC-TenCauKien, never to"
    + " Mark. Tell the user the file's dataIssues and empty grid crossings. dryRun=true checks only: no plan, no review"
    + " window, returns each group's type and the blocked groups; use it first when types are unsure, so a plan never has"
    + " to be cancelled under review. Otherwise opens the review window in Revit and returns"
    + " a planId at once; then wait_for_plan or get_plan_status and commit_plan.",
  inputSchema: {
    dataPath: z.string().min(1).max(1024).regex(/\.json$/i)
      .describe("Full path of the column/1.x file, e.g. D:\\Project\\3_output\\MB_KC_Tang2_column.json."),
    baseLevelId: elementId.optional().describe("Bottom level of the columns; default: the file's meta.level.base by name."),
    topLevelId: elementId.optional().describe("Top level; default: the file's meta.level.top (\"next\" = next level up)."),
    types: typeMapOrNew("C350x1400", "a b×h type in templateFamilyId"),
    templateFamilyId: elementId.optional()
      .describe("Column family in which to create b×h types for type names with no matching type or \"new\"."),
    templateRoundFamilyId: elementId.optional()
      .describe("Round column family (b = diameter, no h) in which to create D<d> types for round type names;"
        + " default: BTC-CotTron_BeTong when loaded."),
    dryRun: z.boolean().optional()
      .describe("Check only (default false): no plan and no review window; returns groups, their type and blocked groups."),
  },
  annotations: propose,
  timeoutMs: 120000,
});

export const proposeWallsFromData = defineTool({
  name: "propose_walls_from_data",
  method: "propose_walls_from_data",
  title: "Propose walls from clean data",
  description:
    "Plan structural walls from a clean wall data file (schema wall/1.0, <name>_wall.json made by the extraction"
    + " pipeline from the drawing read through InnoCAD), without changing the model and without any CAD import or scan."
    + " Each wall is a centreline (ends already moved to the centrelines of the walls it joins, so Revit joins L and T"
    + " corners) with a thickness. Positions are from the data's grid origin (e.g. A-1), which must sit on the Project"
    + " Base Point as propose_grids_from_data built it: the command checks the model's origin grids and flags every group"
    + " if not. One review item per wall type (V300, V220...); walls flagged by the extraction (slivers, odd thickness,"
    + " overlap with a column, outline not split exactly) go to their own item (-xem) for the reviewer. Door gaps the"
    + " extraction bridged (wall/1.1 openings: lift and stair doors, not hatched in the drawing) are one wall here and the"
    + " door opening is cut at commit, from the wall base up to its head height. Levels: baseLevelId"
    + " / topLevelId, else the file's meta.level (top \"next\" = next level up). Type per type name: 'types' entry (ID or"
    + " \"new\"), else the company type BTC-VachKC_<b> of exactly that thickness, else BTC-VachKC_<b> duplicated from"
    + " templateTypeId or the nearest type (company types first), else Blocked. Other types of the right thickness"
    + " (e.g. \"Foundation - 300mm Concrete\") are used only when named in 'types'. Parts of a centreline already covered by a wall are"
    + " skipped at commit. Tell the user the file's dataIssues. Opens the review window in Revit and returns a planId at"
    + " once; then wait_for_plan or get_plan_status and commit_plan.",
  inputSchema: {
    dataPath: z.string().min(1).max(1024).regex(/\.json$/i)
      .describe("Full path of the wall/1.0 file, e.g. D:\\Project\\3_output\\MB_KC_Tang2_wall.json."),
    baseLevelId: elementId.optional().describe("Bottom level of the walls; default: the file's meta.level.base by name."),
    topLevelId: elementId.optional().describe("Top level; default: the file's meta.level.top (\"next\" = next level up)."),
    types: typeMapOrNew("V300", "the company type BTC-VachKC_<b>"),
    templateTypeId: elementId.optional()
      .describe("Basic Wall type to duplicate for thicknesses with no BTC-VachKC_<b> type; default: the nearest type, company types first."),
  },
  annotations: propose,
  timeoutMs: 120000,
});

export const proposeBeamsFromData = defineTool({
  name: "propose_beams_from_data",
  method: "propose_beams_from_data",
  title: "Propose beams from clean data",
  description:
    "Plan structural beams from a clean beam data file (schema beam/1.0, <name>_beam.json made by the extraction"
    + " pipeline from the drawing read through InnoCAD), without changing the model and without any CAD import or scan."
    + " Each beam is one span: a centreline whose ends are already at the centre of the column, wall or beam it sits"
    + " on, with b x h and its name from the drawing (written to Mark). Positions are from the data's grid origin (e.g."
    + " A-1), which must sit on the Project Base Point as propose_grids_from_data built it: the command checks the"
    + " model's origin grids and flags every group if not. One review item per b x h type (B-350x600...); beams flagged"
    + " by the extraction (drawn width differs from the name, several names near) go to their own item (-xem) for the"
    + " reviewer. Not built: beams the drawing gives no size for (returned in unsized: ask the user) and strips that are"
    + " not beams (openings, slab steps). Curved beams: rows with cx, cy, r (e.g. <name>_beam_arc_top050.json) are built"
    + " on the arc of that circle counter-clockwise from (x1,y1) to (x2,y2). Level: levelId, else the file's meta.level.base by name; beam top at the level"
    + " plus meta.top_offset_mm. Type per type name: 'types' entry, else a framing type with exactly that b/h, else a"
    + " b x h type created in templateFamilyId or the company beam family BTC-DamCN_BeTong, else Blocked. Beams on the"
    + " axis of a beam already modeled are skipped at commit. Tell the user unsized and the file's dataIssues. Opens the"
    + " review window in Revit and returns a planId at once; then wait_for_plan or get_plan_status and commit_plan.",
  inputSchema: {
    dataPath: z.string().min(1).max(1024).regex(/\.json$/i)
      .describe("Full path of the beam/1.0 file, e.g. D:/Project/3_output/MB_KC_Tang2_beam.json."),
    levelId: elementId.optional().describe("Level of the beams (beam top); default: the file's meta.level.base by name."),
    types: typeMap("350x600"),
    templateFamilyId: elementId.optional()
      .describe("Structural Framing family for b x h types not in the model; default: BTC-DamCN_BeTong if loaded."),
  },
  annotations: propose,
  timeoutMs: 120000,
});

export const proposeFloorsFromData = defineTool({
  name: "propose_floors_from_data",
  method: "propose_floors_from_data",
  title: "Propose floors from clean data",
  description:
    "Plan structural floors from a clean slab data file (schema slab/1.0, <name>_slab.json made by the extraction"
    + " pipeline from the drawing read through InnoCAD), without changing the model and without tracing beams or any"
    + " CAD import. Each slab is an outline (everything the slab edge encloses, walls and columns included) with a"
    + " thickness and a top offset from the level, and its openings (lift shafts, stairs, ducts: regions marked with an"
    + " X in the drawing) are cut as holes. Positions are from the data's grid origin (e.g. A-1), which must sit on the"
    + " Project Base Point as propose_grids_from_data built it: the command checks the model's origin grids and lowers"
    + " the item if not. One review item per slab (F-S1...). Openings touching the slab edge cannot be cut as holes"
    + " and are returned in notCut. Level: levelId, else the file's meta.level.base by name. Floor type: floorTypeId,"
    + " else the company type BTC_SanKC_<thickness> (created at commit from a floor type with layers), else Blocked. A"
    + " floor overlapping an existing floor is skipped at commit. Tell the user the file's dataIssues and notCut. Opens"
    + " the review window in Revit and returns a planId at once; then wait_for_plan or get_plan_status and commit_plan.",
  inputSchema: {
    dataPath: z.string().min(1).max(1024).regex(/\.json$/i)
      .describe("Full path of the slab/1.0 file, e.g. D:/Project/3_output/MB_KC_Tang2_slab.json."),
    levelId: elementId.optional().describe("Level of the slab top; default: the file's meta.level.base by name."),
    floorTypeId: elementId.optional().describe("Floor type for every slab; default: BTC_SanKC_<thickness>."),
  },
  annotations: propose,
  timeoutMs: 120000,
});

export const proposePilesFromData = defineTool({
  name: "propose_piles_from_data",
  method: "propose_piles_from_data",
  title: "Propose piles and pile caps from clean data",
  description:
    "Plan piles, pile caps and lean concrete from clean data files (schemas pile/1.1 and cap/1.0, <name>_pile.json and"
    + " <name>_cap.json made by the extraction pipeline from the foundation plan read through InnoCAD), without"
    + " changing the model and without any CAD import or scan. Each cap is an outline with a thickness and a top level"
    + " (from the drawing's foundation legend) and the lean concrete outline drawn under it; each pile is a centre and a"
    + " diameter, its head at the cap bottom + embedment and its toe at head - length. Positions are from the data's"
    + " grid origin (e.g. A-1), which must sit on the Project Base Point as propose_grids_from_data built it: the"
    + " command checks the model's origin grids and lowers every item if not. One review item per cap (C-M2.3...) with"
    + " its piles and lean concrete; piles in no cap get one Blocked item (P-NOCAP). Level: capLevelId, else the level"
    + " at the most common cap top; each cap is offset from it to its own top. Cap type: a Foundation Slab type of that"
    + " thickness, else BTC-DaiMong_<t> created at commit. Pile type per diameter: D<d>_L<length> in the company pile"
    + " family BTC-CocTron_BeTong (Depth = length - embedment), reused or created at commit. Lean concrete type:"
    + " lotFloorTypeId, else BTC-BeTongLot_100 (its thickness must match the data). Without the pile family or those"
    + " types, ask the user to allow load_default_family kind=pile first. Caps or piles already modeled at the same"
    + " spot are skipped at commit. Tell the user the file's dataIssues and blocked items. Opens the review window in"
    + " Revit and returns a planId at once; then wait_for_plan or get_plan_status and commit_plan.",
  inputSchema: {
    dataPath: z.string().min(1).max(1024).regex(/\.json$/i)
      .describe("Full path of the pile/1.1 file, e.g. D:/Project/3_output/MB_DaiMong_pile.json."),
    capDataPath: z.string().min(1).max(1024).regex(/\.json$/i).optional()
      .describe("Full path of the cap/1.0 file; default: <name>_cap.json next to dataPath."),
    capLevelId: elementId.optional().describe("Level the caps are offset from; default: the level at the most common cap top."),
    lotFloorTypeId: elementId.optional().describe("Foundation Slab type of the lean concrete; default: BTC-BeTongLot_100."),
    withLot: z.boolean().optional().describe("Model the lean concrete under each cap (default true)."),
    pileFamilyId: elementId.optional().describe("Pile family whose types are reused or created; default: BTC-CocTron_BeTong."),
  },
  annotations: propose,
  timeoutMs: 120000,
});

export const scanCadWalls = defineTool({
  name: "scan_cad_walls",
  method: "scan_cad_walls",
  title: "Scan CAD for walls",
  description:
    "Read structural walls from a CAD drawing. Normally (no layers): from the hatches of the DWG file itself, read from"
    + " disk (a linked CAD's own file, or dwgPath for an imported one) and placed on the CAD by matching lines. Every"
    + " separate area of a hatch is read; a wall is a thin band with open space on both long sides (bands inside a"
    + " larger hatched area, e.g. a floor zone, are not walls). Each wall is weighed like an engineer would: concrete"
    + " hatch pattern (BETONG...) or one shared with the columns, concrete thickness, on a grid, joined to a modeled"
    + " column, on a wall of the storey below, over a modeled pile cap, part of a core (with lift text); masonry"
    + " thickness (unless the hatch is concrete), flat-column proportions or a column/masonry layer name count against."
    + " When pile caps are modeled, a wall over none and on no wall below is always to review. Column-sized hatches and"
    + " strips inside modeled columns are never walls. Model the foundations first. Walls are grouped by thickness: \"w300\" (enough evidence, proposed by default) and \"w300-maybe\" (to"
    + " review, only when included), each with its evidence counts, type suggestions and a scanId for propose_walls."
    + " Model the grids and columns first: the region defaults to the grids' extent and they add evidence. With"
    + " layers: the older reading of parallel line pairs on those layers, for drawings without hatches. Reading a"
    + " large DWG takes up to a minute the first time; repeated scans reuse it. Changes nothing in the model.",
  inputSchema: {
    cadId: elementId.describe("CAD import or link ID from list_cad_sources."),
    viewId,
    levelId: elementId.optional().describe("Base level of the walls. Default: the plan view's level."),
    dwgPath: z.string().min(1).max(1024).optional()
      .describe("Absolute path of the DWG/DXF file of an imported (not linked) CAD. A linked CAD's own file is used by default."),
    region: regionMm.optional(),
    gridToleranceMm: z.number().min(0).max(200).optional().describe("How close to a grid a wall face or centre counts as on it (default 15)."),
    columnMaxLengthMm: z.number().min(0).max(5000).optional()
      .describe("Hatches no longer than this are columns, not walls (default 1000)."),
    layers: layerList("wall outlines").describe("Only for drawings without hatches: layers holding wall outlines as line pairs."),
    textSearchMm: z.number().min(1).max(20000).optional()
      .describe("With layers only: how far from a wall to look for its text."),
  },
  annotations: readOnly,
  timeoutMs: 300000,
});

export const proposeWalls = defineTool({
  name: "propose_walls",
  method: "propose_walls",
  title: "Propose walls from scan",
  description:
    "Plan structural walls from a scan between two levels, without changing the model. One review item per wall group;"
    + " parts of centerlines already covered by a wall are skipped. Groups proposed by default (\"wNNN\" from"
    + " hatches, or with a tag name) are proposed unless listed in 'exclude'; the others only when listed in 'include'. Type per group: 'types' entry, else"
    + " \"BTC-VachKC_<b>\" of exactly that thickness, else an existing concrete Basic Wall within 1 mm (Revit template"
    + " walls such as CW..., Brick, Masonry, Stud are never used), else a new type \"BTC-VachKC_<b>\" duplicated at"
    + " commit from templateTypeId (default: an existing BTC-VachKC_ type, else a concrete one). A 'types' value of"
    + " \"new\" asks for BTC-VachKC_<b> even when another type matches. Opens the review window and returns a planId"
    + " at once; then get_plan_status and commit_plan.",
  inputSchema: {
    scanId: z.string().min(1).max(64).describe("scanId from scan_cad_walls."),
    baseLevelId: elementId.describe("Level at the bottom of the walls."),
    topLevelId: elementId.describe("Level at the top of the walls."),
    baseOffsetMm: z.number().min(-100000).max(100000).optional().describe("Offset from the base level (default 0)."),
    topOffsetMm: z.number().min(-100000).max(100000).optional().describe("Offset from the top level (default 0)."),
    include: z.array(z.string().min(1).max(200)).max(500).optional()
      .describe("Keys of groups not proposed by default to propose as well (\"w300-maybe\", or groups without a tag name)."),
    exclude: z.array(z.string().min(1).max(200)).max(500).optional()
      .describe("Keys of groups not to propose."),
    types: typeMapOrNew("w300", "the company type BTC-VachKC_<b>"),
    templateTypeId: elementId.optional()
      .describe("Basic Wall type to duplicate for groups that get a new type BTC-VachKC_<b>."),
    onlySupported: z.boolean().optional()
      .describe("Keep only walls with a wall or foundation within 500 mm below. Default false."),
    extendToColumns: z.boolean().optional()
      .describe("Extend wall ends to the nearest structural columns at the base level. Default false."),
    columnSearchMm: z.number().min(1).max(20000).optional()
      .describe("How far to look for a column from a wall end (default 3000)."),
    tagParameterName: z.string().min(1).max(200).optional()
      .describe("Text parameter of the wall that receives the group's tag name, e.g. \"Mark\"."),
  },
  annotations: propose,
  timeoutMs: 120000,
});

export const proposeFloors = defineTool({
  name: "propose_floors",
  method: "propose_floors",
  title: "Propose floors from beams and walls",
  description:
    "Plan structural floors on a level from the model, without changing it: centerlines of beams on the level and of"
    + " straight walls crossing it (as shown in a plan view) are traced into closed panels; panels under 1 m² are"
    + " treated as openings. One review item per panel. Floor type: floorTypeId, else BTC_SanKC_150 (150 mm), created"
    + " at commit if missing. Panels overlapping an existing floor are skipped at commit. Place beams and walls first."
    + " Opens the review window and returns a planId at once; then get_plan_status and commit_plan.",
  inputSchema: {
    levelId: elementId.describe("Level of the floors and of the beams that bound them."),
    viewId: elementId.optional()
      .describe("Plan view of the level. Defaults to the active view if it shows this level, else a plan of the level."),
    floorTypeId: elementId.optional().describe("Floor type to use. Default BTC_SanKC_150."),
    offsetMm: z.number().min(-100000).max(100000).optional().describe("Height offset from the level (default 0)."),
  },
  annotations: propose,
  timeoutMs: 120000,
});

export const scanCadColumns = defineTool({
  name: "scan_cad_columns",
  method: "scan_cad_columns",
  title: "Scan CAD for columns",
  description:
    "Read structural columns from a CAD drawing as an engineer would, from every layer: rectangles of column size"
    + " (100-2000 mm, possibly rotated) drawn as polylines or loose lines, each weighed on evidence: at a grid crossing"
    + " or on a grid, filled with a hatch of the DWG file, its size repeated, a mark beside it (\"C1 300x500\"), a column"
    + " or pile cap of the storey below, a column-like layer name; against: inside a wall hatch, a row of pieces of one"
    + " thickness a door apart (a wall cut by doors), a layer named like doors or furniture, alone off every grid,"
    + " crossed by an X but not filled where the drawing fills its crossed columns (a floor opening; needs the DWG"
    + " hatches, so pass dwgPath for an imported CAD)."
    + " Hatches come from the DWG file on disk (a linked CAD's own file, or dwgPath for an imported one); without it"
    + " the scan still works, with less evidence. Groups by mark (\"C1\") or size small side first (\"300x500\"): sure"
    + " groups, and \"300x500-maybe\" groups to review. Model the grids (and the storey below) first: the region"
    + " defaults to the grids' extent and they add evidence. Returns each group's evidence counts, type suggestions"
    + " (exactType or nearestType), mark/size mismatches and a scanId for propose_columns. Round columns are not"
    + " supported. Changes nothing.",
  inputSchema: {
    cadId: elementId.describe("CAD import or link ID from list_cad_sources."),
    viewId,
    levelId: elementId.optional()
      .describe("Base level of the columns, whose columns and pile caps below add evidence. Default: the plan view's level."),
    dwgPath: z.string().min(1).max(1024).optional()
      .describe("Absolute path of the DWG/DXF file of an imported (not linked) CAD, for hatch evidence. A linked CAD's own file is used by default."),
    layers: layerList("column outlines").describe("Optional: only outlines on these CAD layers. Default: every layer, weighed on evidence."),
    region: regionMm.optional(),
  },
  annotations: readOnly,
  timeoutMs: 300000,
});

export const loadDefaultFamily = defineTool({
  name: "load_default_family",
  method: "load_default_family",
  title: "Load default family",
  description:
    "Load a company structural family packaged with the add-in: column BTC-CotCN_BeTong (b/h), round_column"
    + " BTC-CotTron_BeTong (b = diameter, types D<d>), beam BTC-DamCN_BeTong (b/h), or pile BTC-CocTron_BeTong"
    + " (Diameter). For piles it also creates the default cap (BTC-DaiMong_1500) and lean-concrete (BTC-BeTongLot_100)"
    + " Foundation Slab types when missing. Use when a scan reports no suitable type; its familyId is the"
    + " templateFamilyId for propose_columns/propose_beams (templateRoundFamilyId for round columns in"
    + " propose_columns_from_data). Does nothing if already loaded. Confirm with the user first.",
  inputSchema: {
    kind: z.enum(["column", "round_column", "beam", "pile"]).describe("Which family to load."),
  },
  annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true },
  timeoutMs: 60000,
});

export const proposeColumns = defineTool({
  name: "propose_columns",
  method: "propose_columns",
  title: "Propose columns from scan",
  description:
    "Plan structural columns from a scan between two levels, without changing the model. One review item per group"
    + " (mark and size). Columns usually stand at grid crossings: per direction, a column drawn within gridToleranceMm"
    + " (default 15) of centred on a grid or of its face on the grid is set exactly there, other offsets are rounded to"
    + " snapMm (default 5). Items name the crossings (\"A-1\"); columns on one grid only or on none are flagged; grid"
    + " crossings with no column are returned in emptyCrossings for the user to check. A column drawn within 2° of the"
    + " grid direction is set straight; columns drawn twice are placed once; columns already in the model at that spot"
    + " (any family) are skipped. Columns at the spot and size of ones the user rejected on the storey below (the"
    + " committed column plans ending at baseLevelId; a spot built later is no longer rejected) get their own item per group, already rejected (\"Tự bỏ\";"
    + " rejectedAsBelow counts them); the user may still approve it."
    + " Type per group: its entry in 'types', else an existing type with matching b/h, else a b×h type"
    + " created in templateFamilyId. A 'types' value of \"new\" skips the matching: the b×h type in templateFamilyId"
    + " (default BTC-CotCN_BeTong when loaded). The mark goes to the Mark parameter (writeMark, default true). Opens the review"
    + " window and returns a planId at once; then get_plan_status, and commit_plan unless the window already wrote it.",
  inputSchema: {
    scanId: z.string().min(1).max(64).describe("scanId from scan_cad_columns."),
    baseLevelId: elementId.describe("Bottom level of the columns."),
    topLevelId: elementId.describe("Top level of the columns; must be higher than the base level."),
    types: typeMapOrNew("C1", "a b×h type in templateFamilyId"),
    templateFamilyId: elementId.optional()
      .describe("Column family (familyId from a scan type or load_default_family) in which to create types for groups with no matching type or \"new\"."),
    snapMm: z.number().min(0).max(100).optional()
      .describe("Round each column's offset from the nearest grid to this (default 5); 0 keeps the drawing's position."),
    gridToleranceMm: z.number().min(0).max(100).optional()
      .describe("A column drawn this close to centred on a grid, or to its face on the grid, is set exactly there (default 15)."),
    gridMarginMm: z.number().min(0).max(5000).optional()
      .describe("A grid counts as passing through a column when within this of its faces (default 300)."),
    writeMark: z.boolean().optional().describe("Write the column mark to the Mark parameter (default true)."),
  },
  annotations: propose,
  timeoutMs: 120000,
});

export const proposeBeams = defineTool({
  name: "propose_beams",
  method: "propose_beams",
  title: "Propose main beams from CAD",
  description:
    "Plan the main beams of one level from a CAD plan, without changing the model. Model the columns (and walls) below"
    + " the level first: they are the supports. A beam is a pair of parallel CAD lines leaving a column (100-1000 mm"
    + " apart, middle within the column) and reaching the next column or wall in line, across gaps where other beams"
    + " cross. Beams run centre to centre of their supports and split only at supports, not at grid crossings. Marks"
    + " like \"D1 (220x600)\" are read from Text Notes in the view, or from the DWG file itself (dwgPath for an import;"
    + " a link's file is found) when the view has none (the nearest beam parallel to the text, within tagDistanceMm of"
    + " its face, then spread along the beams in line); a mark without size (\"D1\") takes the size of the marks of the"
    + " same name elsewhere when they agree; b comes from the mark, else from the lines; h only from the mark or heightsMm, else"
    + " the group is Blocked: ask the user. The offset from the grid is set like columns (centred or face on the grid"
    + " within gridToleranceMm, else rounded to snapMm). One review item per group (mark and size); beams already in"
    + " the model are skipped. Reports dangling edges (secondary beams or consoles) and unused marks."
    + " Secondary beams are a second step: after the main beams are committed, call again with secondary=true. The"
    + " beams in the model at the level then become supports: a pair of lines leaving a beam's side face (or a wall)"
    + " and reaching the next beam, column or wall is a secondary beam, its ends on the supporting beams' centre lines."
    + " Each is weighed on evidence (mark \"DP1\" or \"D2-X3\", an even division of the supporting span or a grid, dashed"
    + " lines, continuing in line; against: wider or deeper than its support, on a wall hatch, under 1 m, broken lines);"
    + " groups not all sure are never auto-approved. Consoles are not placed."
    + " Opens the review window and returns a planId at once; then get_plan_status and commit_plan.",
  inputSchema: {
    cadId: elementId.describe("CAD import or link ID from list_cad_sources."),
    viewId,
    levelId: elementId.describe("Level the beams are placed on (top of beam at the level plus offsetMm)."),
    dwgPath: z.string().min(1).max(1024).optional()
      .describe("Full path of the CAD's DWG file, for an imported CAD: beam marks like \"D2-X1(350x600)\" are texts in the file, which Revit does not expose."),
    offsetMm: z.number().min(-100000).max(100000).optional().describe("Top of beam above the level (default 0)."),
    layers: layerList("beam edges").describe("Optional: only lines on these CAD layers. Default: every layer."),
    types: typeMap("D1"),
    heightsMm: z.record(z.string(), z.number().min(100).max(5000)).optional()
      .describe("Beam height h per group key for groups whose mark gives no size, e.g. {\"b220\": 500}. Ask the user."),
    templateFamilyId: elementId.optional()
      .describe("Beam family in which to create b×h types. Default: BTC-DamCN_BeTong when loaded (load_default_family kind=beam)."),
    writeMark: z.boolean().optional().describe("Write the beam mark to the Mark parameter (default true)."),
    secondary: z.boolean().optional()
      .describe("Second step, after the main beams are committed: find beams resting on the beams in the model (default false)."),
    snapMm: z.number().min(0).max(100).optional()
      .describe("Round each beam's offset from the nearest grid to this (default 5); 0 keeps the drawing's position."),
    gridToleranceMm: z.number().min(0).max(100).optional()
      .describe("A beam drawn this close to centred on a grid, or to its face on the grid, is set exactly there (default 15)."),
    gridMarginMm: z.number().min(0).max(5000).optional()
      .describe("A grid counts as passing through a beam when within this of its faces (default 300)."),
    minWidthMm: z.number().min(50).max(2000).optional().describe("Narrowest beam (default 100)."),
    maxWidthMm: z.number().min(50).max(3000).optional().describe("Widest beam (default 1000)."),
    probeMm: z.number().min(50).max(3000).optional()
      .describe("How far from a column face the beam edges must start (default 300)."),
    maxGapMm: z.number().min(0).max(10000).optional()
      .describe("Longest break in a beam edge, e.g. where another beam crosses (default 1500)."),
    minCoverage: z.number().min(0.1).max(1).optional()
      .describe("Share of the span the edges must draw (default 0.6)."),
    tagDistanceMm: z.number().min(0).max(10000).optional()
      .describe("How far from a beam's face its mark may be (default 1000)."),
  },
  annotations: propose,
  timeoutMs: 180000,
});

export const scanCadPiles = defineTool({
  name: "scan_cad_piles",
  method: "scan_cad_piles",
  title: "Scan CAD for piles and caps",
  description:
    "Read piles and pile caps from a CAD drawing as an engineer would, from every layer: circles of pile size"
    + " (200-2000 mm) and closed outlines of cap size (400 mm-20 m; closed polylines, or rectangles of loose lines),"
    + " each weighed on evidence. Caps: + piles inside, a grid crossing inside (or a grid through it), a cap mark, a"
    + " repeated size, a cap-like layer; − no pile inside, an outline holding whole caps (building outline, room)."
    + " Piles: + inside a cap, a repeated diameter, a pile symbol (cross, hatch or inner circle), a pile-like layer;"
    + " − a grid bubble (at a grid's end or holding a grid's name), alone. Sure and to-review piles and caps are"
    + " kept; each group and cap carries its evidence. Piles are grouped by diameter (key like \"D600\") and assigned"
    + " to the cap containing them; piles further than 300 mm from every cap belong to none. Each cap's mark (Text"
    + " Note or DWG text, e.g. \"Đ1 (2000x2000x1200)\") gives its thickness; caps are grouped by mark, else by size"
    + " (capGroups). Model the grids first: the region defaults to their extent. Round piles only. Changes nothing.",
  inputSchema: {
    cadId: elementId.describe("CAD import or link ID from list_cad_sources."),
    viewId,
    dwgPath: z.string().min(1).max(1024).optional()
      .describe("Absolute path of the DWG/DXF file of an imported (not linked) CAD, for its hatches and texts. A linked CAD's own file is used by default."),
    pileLayers: layerList("pile circles").describe("Optional: only piles on these CAD layers. Default: every layer, weighed on evidence."),
    capLayers: layerList("pile cap outlines").describe("Optional: only caps on these CAD layers. Default: every layer, weighed on evidence."),
    region: regionMm.optional(),
  },
  annotations: readOnly,
  timeoutMs: 300000,
});

export const proposePiles = defineTool({
  name: "propose_piles",
  method: "propose_piles",
  title: "Propose piles and caps from scan",
  description:
    "Plan piles and pile caps from a scan, without changing the model. One review item per cap: the cap (Foundation"
    + " Slab on capLevelId), its piles (top = cap level − that cap's thickness) and lean concrete under it (withLot)."
    + " Cap thickness per cap group (key from capGroups of the scan): capTypes entry, else capThicknessMm entry, else the"
    + " thickness in the cap mark, else capFloorTypeId for all caps; otherwise the cap is Blocked: ask the user, never"
    + " guess. A thickness with no type of it creates BTC-DaiMong_<h> at commit. Cap edges are squared to the grid and"
    + " rounded to snapMm (default 5), and caps and piles are shifted so their offsets from the grids are multiples of"
    + " snapMm. Piles join only their own cap and lean concrete. Piles in no cap get one Blocked item. Opens the review"
    + " window and returns a planId at once; then get_plan_status and commit_plan.",
  inputSchema: {
    scanId: z.string().min(1).max(64).describe("scanId from scan_cad_piles."),
    capLevelId: elementId.describe("Level at the top of the pile caps."),
    capTypes: typeMap("Đ1")
      .describe("Foundation Slab type per cap group key, e.g. {\"Đ1\": \"12345\", \"2000x2000\": \"12346\"}."),
    capThicknessMm: z.record(z.string(), z.number().min(100).max(5000)).optional()
      .describe("Cap thickness per cap group key in mm, e.g. {\"Đ1\": 1200}, when the drawing does not give it."),
    capFloorTypeId: elementId.optional().describe("Foundation Slab type for every cap without other information."),
    capTemplateTypeId: elementId.optional()
      .describe("Foundation Slab type duplicated to make cap types of a new thickness. Default BTC-DaiMong_1500."),
    withLot: z.boolean().optional().describe("Place lean concrete under caps. Default true."),
    lotFloorTypeId: elementId.optional().describe("Foundation Slab type for lean concrete. Default BTC-BeTongLot_100."),
    lotOffsetMm: z.number().min(0).max(5000).optional().describe("Lean concrete extends this far beyond the cap (default 50)."),
    embedmentMm: z.number().min(0).max(5000).optional().describe("Pile embedment into the cap (default 100)."),
    pileLengthMm: z.number().min(1000).max(150000).optional()
      .describe("Pile length, set on the pile's Length parameter when the family has one."),
    types: typeMap("D600"),
    createMissingTypes: z.boolean().optional()
      .describe("Create a pile type for each diameter without one, duplicated from the nearest type. Default false."),
    snapMm: z.number().min(0).max(100).optional()
      .describe("Round cap sizes and offsets from grids to this (default 5); 0 keeps the drawing's values."),
    join: z.boolean().optional().describe("Join each pile with its cap and lean concrete (default true)."),
  },
  annotations: propose,
  timeoutMs: 120000,
});

export const undoBatch = defineTool({
  name: "undo_batch",
  method: "undo_batch",
  title: "Undo a batch",
  description:
    "Delete the elements created by one write call, identified by its batchId. Types created by that call"
    + " are deleted only if nothing uses them. Confirm with the user first.",
  inputSchema: {
    batchId: z.string().min(1).max(64).describe("batchId returned by a write tool such as load_default_family."),
  },
  annotations: { readOnlyHint: false, destructiveHint: true, idempotentHint: false },
  timeoutMs: 60000,
});
