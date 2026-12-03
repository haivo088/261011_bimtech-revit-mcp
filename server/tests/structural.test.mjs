import assert from "node:assert/strict";
import test from "node:test";
import { bridge, mcpClient } from "./helpers.mjs";

test("write tools are marked as such, read tools are not", async (t) => {
  const options = await bridge(t, () => {});
  const client = await mcpClient(t, options.port);
  const { tools } = await client.listTools();
  const annotations = Object.fromEntries(tools.map((tool) => [tool.name, tool.annotations]));
  assert.equal(annotations.load_default_family.readOnlyHint, false);
  assert.equal(annotations.load_default_family.destructiveHint, false);
  assert.equal(annotations.propose_columns_from_data.readOnlyHint, true);
  assert.equal(annotations.propose_beams_from_data.readOnlyHint, true);
  assert.equal(annotations.propose_change_type.readOnlyHint, true);
  assert.equal(annotations.propose_change_type.destructiveHint, false);
  assert.equal(annotations.undo_batch.readOnlyHint, false);
  assert.equal(annotations.undo_batch.destructiveHint, true);
  // CAD is read outside Revit (InnoCAD); the old tools that read it inside Revit are gone.
  for (const name of ["list_cad_sources", "scan_cad_columns", "scan_cad_walls", "scan_cad_piles", "propose_grids",
    "propose_columns", "propose_walls", "propose_beams", "propose_piles", "analyze_cad", "run_recognition", "export_cad_case"]) {
    assert.equal(annotations[name], undefined, name);
  }
});

test("undo_batch rejects malformed input before contacting Revit", async (t) => {
  let contacted = false;
  const options = await bridge(t, (socket) => { contacted = true; socket.destroy(); });
  const client = await mcpClient(t, options.port);
  const invalidCalls = [
    { name: "undo_batch", arguments: {} },
  ];
  for (const call of invalidCalls) {
    const result = await client.callTool(call);
    assert.equal(result.isError, true, JSON.stringify(call));
  }
  assert.equal(contacted, false);
});

test("family tools reject malformed input before contacting Revit", async (t) => {
  let contacted = false;
  const options = await bridge(t, (socket) => { contacted = true; socket.destroy(); });
  const client = await mcpClient(t, options.port);
  const invalidCalls = [
    { name: "load_default_family", arguments: {} },
    { name: "load_default_family", arguments: { kind: "wall" } },
  ];
  for (const call of invalidCalls) {
    const result = await client.callTool(call);
    assert.equal(result.isError, true, JSON.stringify(call));
  }
  assert.equal(contacted, false);
});

test("level and grid proposals forward their input unchanged", async (t) => {
  const requests = [];
  const options = await bridge(t, (socket, request) => {
    requests.push(request);
    socket.end(JSON.stringify({ jsonrpc: "2.0", id: request.id, result: { plan: null } }) + "\n");
  });
  const client = await mcpClient(t, options.port);
  const levelArgs = {
    levels: [
      { name: "Tầng 1", elevationMm: 0, cadFile: "D:\DuAn\S-101.DWG" },
      { name: "Tầng 2", elevationMm: 3600, cadFile: "D:\DuAn\S-201.dwg", mode: "link" },
      { name: "Mái", elevationMm: 7200, cadUnit: "auto" },
    ],
    viewTemplate: "KC - Mặt bằng",
    scale: 100,
    proposeLevelCleanup: false,
  };
  assert.equal((await client.callTool({ name: "propose_levels", arguments: levelArgs })).isError, false);
  const dataArgs = { dataPath: "D:/DuAn/3_output/MB_KC_Tang2_grid.json", pin: false, gridMarginMm: 500 };
  assert.equal((await client.callTool({ name: "propose_grids_from_data", arguments: dataArgs })).isError, false);
  const columnArgs = {
    dataPath: "D:/DuAn/3_output/MB_KC_Tang2_column.json", baseLevelId: "694", types: { C350x1400: "new" }, templateRoundFamilyId: "4567",
  };
  assert.equal((await client.callTool({ name: "propose_columns_from_data", arguments: columnArgs })).isError, false);
  const wallArgs = { dataPath: "D:/DuAn/3_output/MB_KC_Tang2_wall.json", topLevelId: "354083", types: { V300: "new" } };
  assert.equal((await client.callTool({ name: "propose_walls_from_data", arguments: wallArgs })).isError, false);
  const beamArgs = { dataPath: "D:/DuAn/3_output/MB_KC_Tang2_beam.json", levelId: "694", types: { "350x600": "12345" } };
  assert.equal((await client.callTool({ name: "propose_beams_from_data", arguments: beamArgs })).isError, false);
  const slabArgs = { dataPath: "D:/DuAn/3_output/MB_KC_Tang2_slab.json", floorTypeId: "777" };
  assert.equal((await client.callTool({ name: "propose_floors_from_data", arguments: slabArgs })).isError, false);
  const pileArgs = { dataPath: "D:/DuAn/3_output/MB_DaiMong_pile.json", capLevelId: "353872", withLot: true };
  assert.equal((await client.callTool({ name: "propose_piles_from_data", arguments: pileArgs })).isError, false);
  assert.deepEqual(requests.map((request) => request.method),
    ["propose_levels", "propose_grids_from_data", "propose_columns_from_data", "propose_walls_from_data",
      "propose_beams_from_data", "propose_floors_from_data", "propose_piles_from_data"]);
  assert.deepEqual(requests[0].params, levelArgs);
  assert.deepEqual(requests[1].params, dataArgs);
  assert.deepEqual(requests[2].params, columnArgs);
  assert.deepEqual(requests[3].params, wallArgs);
  assert.deepEqual(requests[4].params, beamArgs);
  assert.deepEqual(requests[5].params, slabArgs);
  assert.deepEqual(requests[6].params, pileArgs);
});

test("level and grid proposals reject malformed input before contacting Revit", async (t) => {
  let contacted = false;
  const options = await bridge(t, (socket) => { contacted = true; socket.destroy(); });
  const client = await mcpClient(t, options.port);
  const invalidCalls = [
    { name: "propose_levels", arguments: {} },
    { name: "propose_levels", arguments: { levels: [] } },
    { name: "propose_levels", arguments: { levels: [{ name: "", elevationMm: 0 }] } },
    { name: "propose_levels", arguments: { levels: [{ name: "Tầng 1" }] } },
    { name: "propose_levels", arguments: { levels: [{ name: "Tầng 1", elevationMm: 0, cadFile: "D:\S-101.pdf" }] } },
    { name: "propose_levels", arguments: { levels: [{ name: "Tầng 1", elevationMm: 0, mode: "copy" }] } },
    { name: "propose_levels", arguments: { levels: [{ name: "Tầng 1", elevationMm: 0, cadUnit: "inch" }] } },
    { name: "propose_levels", arguments: { levels: [{ name: "Tầng 1", elevationMm: 0 }], scale: 0 } },
    { name: "suggest_levels_from_folder", arguments: {} },
    { name: "propose_grids_from_data", arguments: {} },
    { name: "propose_grids_from_data", arguments: { dataPath: "" } },
    { name: "propose_grids_from_data", arguments: { dataPath: "D:/DuAn/S-201.dwg" } },
    { name: "propose_grids_from_data", arguments: { dataPath: "D:/DuAn/grid.json", gridMarginMm: -1 } },
    { name: "propose_columns_from_data", arguments: {} },
    { name: "propose_columns_from_data", arguments: { dataPath: "D:/DuAn/column.dwg" } },
    { name: "propose_columns_from_data", arguments: { dataPath: "D:/DuAn/column.json", baseLevelId: "L2" } },
    { name: "propose_columns_from_data", arguments: { dataPath: "D:/DuAn/column.json", templateRoundFamilyId: "BTC-CotTron" } },
    { name: "propose_walls_from_data", arguments: {} },
    { name: "propose_walls_from_data", arguments: { dataPath: "D:/DuAn/wall.csv" } },
    { name: "propose_walls_from_data", arguments: { dataPath: "D:/DuAn/wall.json", types: { V300: "abc" } } },
    { name: "propose_beams_from_data", arguments: {} },
    { name: "propose_floors_from_data", arguments: {} },
    { name: "propose_floors_from_data", arguments: { dataPath: "D:/DuAn/slab.dxf" } },
    { name: "propose_floors_from_data", arguments: { dataPath: "D:/DuAn/slab.json", floorTypeId: "abc" } },
    { name: "propose_beams_from_data", arguments: { dataPath: "D:/DuAn/beam.csv" } },
    { name: "propose_piles_from_data", arguments: {} },
    { name: "propose_piles_from_data", arguments: { dataPath: "D:/DuAn/pile.dwg" } },
    { name: "propose_piles_from_data", arguments: { dataPath: "D:/DuAn/pile.json", capDataPath: "D:/DuAn/cap.csv" } },
    { name: "propose_piles_from_data", arguments: { dataPath: "D:/DuAn/pile.json", capLevelId: "L0" } },
    { name: "propose_beams_from_data", arguments: { dataPath: "D:/DuAn/beam.json", types: { "350x600": "new" } } },
  ];
  for (const call of invalidCalls) {
    const result = await client.callTool(call);
    assert.equal(result.isError, true, JSON.stringify(call));
  }
  assert.equal(contacted, false);
});

test("floor tools forward their input unchanged", async (t) => {
  const requests = [];
  const options = await bridge(t, (socket, request) => {
    requests.push(request);
    socket.end(JSON.stringify({ jsonrpc: "2.0", id: request.id, result: { plan: null } }) + "\n");
  });
  const client = await mcpClient(t, options.port);
  const calls = [
    { name: "propose_floors", arguments: { levelId: "694", floorTypeId: "777", offsetMm: -50 } },
  ];
  for (const call of calls) assert.equal((await client.callTool(call)).isError, false, call.name);
  assert.deepEqual(requests.map((request) => request.method), calls.map((call) => call.name));
  calls.forEach((call, index) => assert.deepEqual(requests[index].params, call.arguments));
});

test("floor tools reject malformed input before contacting Revit", async (t) => {
  let contacted = false;
  const options = await bridge(t, (socket) => { contacted = true; socket.destroy(); });
  const client = await mcpClient(t, options.port);
  const invalidCalls = [
    { name: "propose_floors", arguments: {} },
    { name: "propose_floors", arguments: { levelId: "L2" } },
  ];
  for (const call of invalidCalls) {
    const result = await client.callTool(call);
    assert.equal(result.isError, true, JSON.stringify(call));
  }
  assert.equal(contacted, false);
});

test("propose_change_type forwards element and type IDs", async (t) => {
  const requests = [];
  const options = await bridge(t, (socket, request) => {
    requests.push(request);
    socket.end(JSON.stringify({ jsonrpc: "2.0", id: request.id, result: { plan: null } }) + "\n");
  });
  const client = await mcpClient(t, options.port);
  const args = { elementIds: ["1001", "1002"], typeId: "777" };
  assert.equal((await client.callTool({ name: "propose_change_type", arguments: args })).isError, false);
  assert.equal(requests[0].method, "propose_change_type");
  assert.deepEqual(requests[0].params, args);
});

test("propose_change_type rejects malformed input before contacting Revit", async (t) => {
  let contacted = false;
  const options = await bridge(t, (socket) => { contacted = true; socket.destroy(); });
  const client = await mcpClient(t, options.port);
  const invalidCalls = [
    { name: "propose_change_type", arguments: {} },
    { name: "propose_change_type", arguments: { elementIds: ["1001"] } },
    { name: "propose_change_type", arguments: { elementIds: [], typeId: "777" } },
    { name: "propose_change_type", arguments: { elementIds: ["W-1"], typeId: "777" } },
    { name: "propose_change_type", arguments: { elementIds: ["1001"], typeId: "new" } },
  ];
  for (const call of invalidCalls) {
    const result = await client.callTool(call);
    assert.equal(result.isError, true, JSON.stringify(call));
  }
  assert.equal(contacted, false);
});
