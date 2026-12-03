import { z } from "zod";
import { defineTool, readOnly } from "./define.js";
import { elementId } from "./schemas.js";

// Structure from clean data: the CAD is read outside Revit (InnoCAD MCP + extraction scripts) into data files;
// propose_<kind>_from_data plans the elements → the user reviews the plan in Revit → commit_plan.
// Geometry stays in the add-in; tools exchange planId and summaries only.

const typeMap = (example: string) => z.record(z.string(), elementId).optional()
  .describe(`Type to use per group key, e.g. {"${example}": "12345"}. Overrides automatic matching.`);
// Walls and columns also take "new": that group gets a new company type even when an existing type has its size.
const typeMapOrNew = (example: string, newType: string) =>
  z.record(z.string(), z.union([elementId, z.literal("new")])).optional()
    .describe(`Type to use per group key: an existing type ID, or "new" for ${newType}, e.g. {"${example}": "12345",`
      + ` "${example}b": "new"}. Overrides automatic matching.`);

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
    + " Revit, then get_plan_status and commit_plan. After the commit check each item's cadWarning (wrong DWG unit).",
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

export const proposeGridsFromData = defineTool({
  name: "propose_grids_from_data",
  method: "propose_grids_from_data",
  title: "Propose grids from clean data",
  description:
    "Plan grids from a clean grid data file (schema grid/1.0, <name>_grid.json made by the CAD extraction pipeline),"
    + " without changing the model and without any CAD import: names, positions, bubble ends and CAD handles come from"
    + " the file, which was already checked (dimensions, name sequence, unit). The data's origin (e.g. A-1) sits on the"
    + " Project Base Point. One review item per grid; names already in the model, duplicate or"
    + " missing names are Blocked. The plan file keeps each grid's CAD handle and source hash (Revit grids have no Comments). Files with"
    + " another schema version, a unit other than mm or a rotated grid system are refused. The last item X1 makes"
    + " every grid span every level and every level span the grids. Tell the user the file's dataIssues. Opens the review window in Revit and returns a"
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

export const loadDefaultFamily = defineTool({
  name: "load_default_family",
  method: "load_default_family",
  title: "Load default family",
  description:
    "Load a company structural family packaged with the add-in: column BTC-CotCN_BeTong (b/h), round_column"
    + " BTC-CotTron_BeTong (b = diameter, types D<d>), beam BTC-DamCN_BeTong (b/h), or pile BTC-CocTron_BeTong"
    + " (Diameter). For piles it also creates the default cap (BTC-DaiMong_1500) and lean-concrete (BTC-BeTongLot_100)"
    + " Foundation Slab types when missing. Use when no suitable type exists; its familyId is the"
    + " template family of the *_from_data tools (templateRoundFamilyId for round columns in propose_columns_from_data). Does nothing if already loaded. Confirm with the user first.",
  inputSchema: {
    kind: z.enum(["column", "round_column", "beam", "pile"]).describe("Which family to load."),
  },
  annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true },
  timeoutMs: 60000,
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
