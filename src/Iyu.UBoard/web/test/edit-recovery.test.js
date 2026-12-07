import test from 'node:test';
import assert from 'node:assert/strict';
import { createAssistant } from '../src/agent-loop.js';
import { expressionProblem, fieldPaths, permissionProblem } from '../src/odata.js';
import { CATALOG, calls, makeWorld, say } from '../testkit/world.js';

const ask = async (world, text = 'Do it.') => createAssistant(world.assistantDeps()).send(text);
const toolAnswers = (world, i) => world.modelRequests()[i].body.messages.filter(m => m.role === 'tool').map(m => m.content);

const kpi = name => ({ from: 'odata', path: `/$data/Orders?$apply=aggregate(Total with sum as ${name})`, fields: { [name]: { at: `/value/0/${name}` } } });
const stat = (of, show) => ({ as: 'stat', of, show });

// ---------------------------------------------------------------- a function where a field is expected

test('an unknown function is answered as a function, not as a field, and the turn goes on', async () => {
  const world = makeWorld({
    model: [
      calls(['read_catalog', {}], ['query_data', { entity: 'Orders', apply: "compute(concat(toString(year(OrderDate)),'/') as YM)/groupby((YM),aggregate($count as N))" }]),
      say('I will use a numeric key.'),
    ],
  });
  const result = await ask(world, 'Orders by month as one line.');

  assert.equal(world.dataRequests().length, 0, 'nothing was sent');
  assert.equal(result.outcome, 'done', 'not a permission stop: the model is asked again');
  const answer = toolAnswers(world, 1).at(-1);
  assert.match(answer, /toString is not a function/);
  assert.match(answer, /year\(OrderDate\) mul 100 add month\(OrderDate\)/);
  assert.doesNotMatch(answer, /not a field you can read/);
  assert.doesNotMatch(answer, /alternatives/, 'no field is offered for a function name');
});

test('arithmetic written with symbols is answered with the OData words for it', () => {
  const problem = expressionProblem({ entity: 'Orders', apply: 'compute(year(OrderDate)*100+month(OrderDate) as YM)/groupby((YM),aggregate($count as N))' });
  assert.equal(problem.rule, 'operator');
  assert.match(problem.message, /mul/);
  assert.match(problem.message, /add/);
  // the words themselves pass, and so does a literal holding the symbols
  assert.equal(expressionProblem({ entity: 'Orders', apply: 'compute(year(OrderDate) mul 100 add month(OrderDate) as YM)/groupby((YM),aggregate($count as N))' }), undefined);
  assert.equal(expressionProblem({ entity: 'Orders', filter: "Status eq 'a+b*c'", top: 5 }), undefined);
});

test('functions, operators followed by a bracket, lambdas and Edm type names are not read as fields', () => {
  assert.deepEqual(fieldPaths("cast(year(OrderDate),Edm.String) eq '2026' and (Total gt 1) and not (Total lt 0)"), ['OrderDate', 'Total']);
  assert.deepEqual(fieldPaths('Region/Name in (\'A\',\'B\')'), ['Region/Name']);
  assert.equal(expressionProblem({ entity: 'Orders', apply: "compute(concat(cast(year(OrderDate),Edm.String),'-') as YM)/groupby((YM),aggregate($count as N))" }), undefined);
  assert.equal(permissionProblem(CATALOG, { entity: 'Orders', apply: "compute(concat(cast(year(OrderDate),Edm.String),'-') as YM)/groupby((YM),aggregate($count as N))" }), undefined);
  assert.equal(expressionProblem({ entity: 'Orders', apply: "compute(format(OrderDate,'yyyy-MM') as YM)/groupby((YM),aggregate($count as N))" }).rule, 'function');
});

test('a board whose read calls an unknown function is refused before saving, as a function', async () => {
  const world = makeWorld({
    model: [
      calls(['read_catalog', {}], ['patch_board', { patch: [
        { op: 'add', path: '/data', value: { m: { from: 'odata', path: "/$data/Orders?$apply=compute(format(OrderDate,'yyyy-MM') as YM)/groupby((YM),aggregate($count as N))", list: '/value', key: 'YM' } } },
      ] }]),
      say('ok'),
    ],
  });
  const result = await ask(world);
  assert.equal(world.boardWrites().length, 0);
  assert.equal(result.outcome, 'done');
  assert.match(toolAnswers(world, 1).at(-1), /format is not a function/);
});

// ---------------------------------------------------------------- an empty board, and edits that refuse each other

test('on a new board an entry is added under /data although the board has no data yet', async () => {
  const world = makeWorld({
    model: [
      calls(['patch_board', { patch: [
        { op: 'add', path: '/data/total', value: kpi('Revenue') },
        { op: 'add', path: '/data/count', value: kpi('Count') },
        { op: 'add', path: '/parts/a', value: stat('total', 'Revenue') },
        { op: 'add', path: '/parts/b', value: stat('count', 'Count') },
        { op: 'add', path: '/layout/items/-', value: ['a', 6] },
        { op: 'add', path: '/layout/items/-', value: ['b', 6] },
      ] }]),
      say('Two KPIs.'),
    ],
  });
  const result = await ask(world, 'Two KPIs.');
  assert.equal(result.outcome, 'done');
  assert.equal(world.boardWrites().length, 1);
  assert.deepEqual(Object.keys(result.document.data), ['total', 'count']);
});

test('two adds of the same path in one patch are refused for the overwrite, before the board check', async () => {
  const world = makeWorld({
    model: [
      calls(['patch_board', { patch: [
        { op: 'add', path: '/data', value: { total: kpi('Revenue') } },
        { op: 'add', path: '/data', value: { count: kpi('Count') } },
        { op: 'add', path: '/parts', value: { a: stat('total', 'Revenue') } },
        { op: 'add', path: '/layout/items/-', value: ['a', 6] },
      ] }]),
      say('I will add each entry at its own path.'),
    ],
  });
  const result = await ask(world);
  assert.equal(world.boardWrites().length, 0);
  const answer = toolAnswers(world, 1).at(-1);
  assert.match(answer, /operation 1 adds \/data again/);
  assert.match(answer, /\/data\/<name>/);
  assert.equal(result.steps.find(s => s.kind === 'board').outcome, 'rejected');
});

test('a second refusal for a different reason gets one more try; the third is the last', async () => {
  const badKind = id => [{ op: 'add', path: `/parts/${id}`, value: { as: 'chart.donut-3d' } }, { op: 'add', path: '/layout/items/-', value: id }];
  const twice = [{ op: 'add', path: '/data', value: { total: kpi('Revenue') } }, { op: 'add', path: '/data', value: { count: kpi('Count') } }];
  const good = [{ op: 'add', path: '/data/total', value: kpi('Revenue') }, { op: 'add', path: '/parts/a', value: stat('total', 'Revenue') }, { op: 'add', path: '/layout/items/-', value: ['a', 6] }];
  const world = makeWorld({
    model: [calls(['patch_board', { patch: twice }]), calls(['patch_board', { patch: badKind('x') }]), calls(['patch_board', { patch: good }]), say('Saved.')],
  });
  const result = await ask(world);
  assert.equal(result.outcome, 'done');
  assert.equal(world.boardWrites().length, 1);

  const stubborn = makeWorld({
    model: [calls(['patch_board', { patch: twice }]), calls(['patch_board', { patch: badKind('x') }]), calls(['patch_board', { patch: badKind('y') }]), calls(['patch_board', { patch: good }]), say('unreachable')],
  });
  const stopped = await ask(stubborn);
  assert.equal(stopped.outcome, 'rejected');
  assert.equal(stubborn.boardWrites().length, 0);
  assert.equal(stubborn.queue.length, 2, 'no fourth edit is asked for');
});
