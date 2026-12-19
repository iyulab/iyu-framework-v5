import test from 'node:test';
import assert from 'node:assert/strict';
import { createAssistant } from '../src/agent-loop.js';
import { afterApplyProblem, buildODataUrl, bulkProblem, catalogForModel, closest, expressionProblem, fieldPaths, literalProblem, parseODataUrl, permissionProblem } from '../src/odata.js';
import { CATALOG, CATALOG_PLAIN, FIRST_PATCH, calls, json, makeWorld, recorder, say } from '../testkit/world.js';

const ask = async (world, text = 'Do it.') => createAssistant(world.assistantDeps()).send(text);

// ---------------------------------------------------------------- permission: stop before any request

test('a field the person cannot read stops the turn before any read, and names an alternative', async () => {
  const world = makeWorld({
    model: [calls(['read_catalog', {}], ['query_data', { entity: 'Orders', apply: 'groupby((Id),aggregate(Margin with sum as M))' }]), say('unreachable')],
  });
  const result = await ask(world, 'Show margin by product.');

  assert.equal(world.dataRequests().length, 0, 'no OData request left the page');
  assert.equal(result.outcome, 'blocked');
  assert.equal(result.failure.kind, 'permission');
  assert.equal(result.failure.field, 'Orders.Margin');
  assert.equal(result.failure.reason, 'locked');
  assert.ok(result.failure.alternatives.includes('Orders.Total'));
  assert.ok(!result.failure.alternatives.includes('Orders.Margin'));
  assert.match(result.reply, /Orders\.Margin is hidden by a read policy/);
  assert.match(result.reply, /Nothing was read or changed/);
  const stop = result.steps.at(-1);
  assert.equal(stop.label, 'Stopped before querying');
  assert.equal(stop.outcome, 'blocked');
  assert.equal(world.modelRequests().length, 1, 'the model is not asked again');
});

const toolAnswers = world => world.modelRequests().at(-1).body.messages.filter(m => m.role === 'tool').map(m => JSON.parse(m.content));

test('a name the catalog does not list is told to the model with the names near it, and the turn goes on', async () => {
  const world = makeWorld({
    model: [
      calls(['query_data', { entity: 'Orders', apply: 'groupby((Status),aggregate(TotalAmount with sum as T))' }]),
      calls(['query_data', { entity: 'Orders', apply: 'groupby((Status),aggregate(Total with sum as T))' }]),
      say('Here it is.'),
    ],
  });
  const result = await ask(world);
  assert.equal(result.outcome, 'done');
  assert.equal(result.reply, 'Here it is.');
  assert.equal(world.dataRequests().length, 1, 'only the read of a listed field left the page');
  const told = toolAnswers(world).find(answer => answer.refused === 'unknown-name');
  assert.equal(told.field, 'Orders.TotalAmount');
  assert.ok(told.alternatives.includes('Orders.Total'));
});

test('the model is told what people call a field and its values, and the values themselves', () => {
  const property = (name, type, more) => ({ name, type, nullable: false, readable: true, ...more });
  const { entities: [orders, plain] } = catalogForModel({
    entities: [
      {
        name: 'Orders', readable: true, label: '주문', description: 'One line a sale.', links: [],
        properties: [
          property('Total', 'Edm.Decimal', { label: '주문 합계', description: 'With tax.' }),
          property('OrderDate', 'Edm.DateOnly', { label: 'Order date' }),
          property('Status', 'Sales.OrderStatus', { members: ['paid', 'pending'], memberLabels: { paid: '결제됨', pending: 'Pending' } }),
          { ...property('Margin', 'Edm.Decimal'), readable: false },
        ],
      },
      { name: 'Regions', readable: true, label: null, description: null, links: [], properties: [property('Name', 'Edm.String', { label: null, description: null, members: null, memberLabels: null })] },
    ],
  });
  assert.equal(orders.means, '주문 — One line a sale.');
  assert.deepEqual(orders.fields, [
    'Total:Edm.Decimal (주문 합계 — With tax.)',
    'OrderDate:Edm.DateOnly', // a label that only spells the name out adds nothing
    'Status:Sales.OrderStatus [paid = 결제됨, pending]',
  ]);
  assert.deepEqual(orders.locked, ['Margin']);
  assert.deepEqual(plain, { name: 'Regions', fields: ['Name:Edm.String'], links: [] }); // a host that labels nothing
});

test('a refused read of whole rows is told to name its fields; one that named them is only told it may not', async () => {
  const told = async query => {
    const world = makeWorld({ model: [calls(['read_catalog', {}], ['query_data', { entity: 'Orders', top: 10, ...query }]), say('Sorry.')], odata: () => json(403, {}) });
    await ask(world);
    return toolAnswers(world).find(answer => answer.status === 403).error;
  };
  assert.match(await told({}), /name the fields you need in select/);
  assert.match(await told({ select: ['Total'], expand: [{ link: 'Region' }] }), /name the fields you need in select/);
  assert.doesNotMatch(await told({ select: ['Total'] }), /select/);
});

test('the same unknown name again, or a third one, ends the turn', async () => {
  const read = field => calls(['query_data', { entity: 'Orders', select: [field], top: 10 }]);
  const same = makeWorld({ model: [read('Nope'), read('Nope'), say('unreachable')] });
  const stopped = await ask(same);
  assert.equal(stopped.outcome, 'blocked');
  assert.equal(stopped.failure.field, 'Orders.Nope');
  assert.equal(same.modelRequests().length, 2);

  const guesses = makeWorld({ model: [read('Nope'), read('Nada'), read('Nil'), say('unreachable')] });
  assert.equal((await ask(guesses)).failure.field, 'Orders.Nil');
  assert.equal(guesses.modelRequests().length, 3);
  assert.equal(same.dataRequests().length + guesses.dataRequests().length, 0);
});

test('with the host\'s locked-field display off, a hidden field is answered exactly as one that does not exist', async () => {
  const answerFor = async field => {
    const world = makeWorld({ catalog: CATALOG_PLAIN, model: [calls(['query_data', { entity: 'Orders', select: [field], top: 10 }]), say('It is not available.')] });
    const result = await ask(world);
    assert.equal(world.dataRequests().length, 0);
    assert.equal(result.outcome, 'done');
    return JSON.stringify(toolAnswers(world).find(answer => answer.refused)).replaceAll(field, '<field>');
  };
  assert.equal(await answerFor('Margin'), await answerFor('Zzzzzz'));
});

test('an edit that reads an unknown name is not saved, and the corrected one is', async () => {
  const patch = field => [
    { op: 'add', path: '/data', value: { m: { from: 'odata', path: `/$data/Orders?$apply=groupby((Status),aggregate(${field} with sum as M))`, list: '/value' } } },
    { op: 'add', path: '/parts/m', value: { as: 'chart.bar', of: 'm', x: 'Status', y: 'M' } },
    { op: 'add', path: '/layout/items/-', value: 'm' },
  ];
  const world = makeWorld({ model: [calls(['patch_board', { patch: patch('TotalAmount') }]), calls(['patch_board', { patch: patch('Total') }]), say('Added.')] });
  const result = await ask(world);
  assert.equal(result.outcome, 'done');
  assert.equal(world.boardWrites().length, 1);
  assert.ok(!JSON.stringify(world.boardWrites()[0]).includes('TotalAmount'));
});

test('the catalog is read by the loop itself when the model goes straight to a query', async () => {
  const world = makeWorld({ model: [calls(['query_data', { entity: 'Orders', select: ['Margin'], top: 10 }])] });
  const result = await ask(world);
  assert.equal(world.requests.filter(r => r.url === '/uboard/catalog').length, 1);
  assert.equal(result.steps[0].label, 'Read the catalog');
  assert.equal(world.dataRequests().length, 0);
});

test('a field behind a link is checked too, and so is an entity that is not in the catalog', async () => {
  const through = permissionProblem(CATALOG, { entity: 'Orders', apply: 'groupby((Customer/Email),aggregate($count as N))' });
  assert.equal(through.field, 'Orders.Customer/Email');
  assert.equal(through.reason, 'locked');
  assert.deepEqual(through.alternatives.slice(0, 2), ['Customers.Name', 'Customers.Id']); // the same kind of field first (text for text)
  assert.equal(permissionProblem(CATALOG, { entity: 'Orders', apply: 'groupby((Customer/Name),aggregate(Total with sum as T))' }), undefined);
  const missing = permissionProblem(CATALOG, { entity: 'Salaries', top: 5 });
  assert.deepEqual({ field: missing.field, reason: missing.reason }, { field: 'Salaries', reason: 'entity-absent' });
  assert.ok(missing.alternatives.includes('Orders'));
  const expanded = permissionProblem(CATALOG, { entity: 'Orders', top: 5, expand: [{ link: 'Customer', select: ['Name', 'Email'] }] });
  assert.equal(expanded.field, 'Orders.Customer/Email');
});

test('the words of an OData expression are not mistaken for fields, and what a read names itself is not either', () => {
  assert.deepEqual(fieldPaths("Status eq 'Paid' and OrderDate ge 2026-01-01 and year(OrderDate) eq 2026"), ['Status', 'OrderDate']);
  assert.deepEqual(fieldPaths('groupby((Region/Name),aggregate(Total with sum as Revenue, $count as Orders))'), ['Region/Name', 'Total']);
  assert.deepEqual(fieldPaths("Name eq 'it''s Margin'"), ['Name']);
  assert.equal(permissionProblem(CATALOG, { entity: 'Orders', apply: 'groupby((Region/Name),aggregate(Total with sum as Revenue))', orderby: 'Revenue desc', top: 5 }), undefined);
  assert.equal(permissionProblem(CATALOG, { entity: 'Orders', filter: "Status eq 'Margin' and Total gt 10.5", top: 5 }), undefined);
});

test('a board that would read something the person cannot read is refused before it is saved', async () => {
  const hidden = [
    { op: 'add', path: '/data', value: { m: { from: 'odata', path: '/$data/Orders?$apply=groupby((Id),aggregate(Margin with sum as M))', list: '/value' } } },
    { op: 'add', path: '/parts/m', value: { as: 'chart.bar', of: 'm', x: 'Id', y: 'M' } },
    { op: 'add', path: '/layout/items/-', value: 'm' },
  ];
  const world = makeWorld({ model: [calls(['patch_board', { patch: hidden }])] });
  const result = await ask(world);
  assert.equal(result.outcome, 'blocked');
  assert.equal(result.failure.field, 'Orders.Margin');
  assert.equal(world.boardWrites().length, 0);
  assert.equal(world.dataRequests().length, 0);
});

// ---------------------------------------------------------------- large data: aggregate first, page the rest

test('a read with neither $apply nor $top is refused with advice and never sent', async () => {
  const world = makeWorld({ model: [calls(['query_data', { entity: 'Orders' }]), say('I will aggregate instead.')] });
  const result = await ask(world);
  assert.equal(world.dataRequests().length, 0);
  assert.equal(result.outcome, 'done');
  const advice = world.modelRequests()[1].body.messages.find(m => m.role === 'tool').content;
  assert.match(advice, /aggregate-first/);
  assert.match(advice, /\$apply=groupby/);
  assert.match(advice, /\$top=50&\$count=true/);
  assert.equal(result.steps.find(s => s.kind === 'query').outcome, 'refused');
});

test('a read asking for more than 100 rows is refused, and a $filter alone is not an aggregate', () => {
  assert.equal(bulkProblem({ entity: 'Orders', top: 5000 }).rule, 'top');
  assert.equal(bulkProblem({ entity: 'Orders', apply: 'groupby((Status),aggregate($count as N))', top: 101 }).rule, 'top');
  assert.equal(bulkProblem({ entity: 'Orders', apply: "filter(Status eq 'Paid')" }).rule, 'aggregate-first');
  assert.equal(bulkProblem({ entity: 'Orders', top: 100 }), undefined);
  assert.equal(bulkProblem({ entity: 'Orders', top: 0 }).rule, 'top');
  assert.equal(bulkProblem({ entity: 'Orders', apply: 'aggregate(Total with sum as T)' }), undefined);
});

test('a table reads one page of 50 rows with the count, as written, and the model gets at most 100 rows back', async () => {
  const rows = Array.from({ length: 50 }, (_, i) => ({ Id: i, Total: i * 2, '@odata.id': `Orders(${i})` }));
  const world = makeWorld({
    odata: () => json(200, { '@odata.count': 4218306, value: rows }),
    model: [calls(['query_data', { entity: 'Orders', orderby: 'OrderDate desc', top: 50, count: true }]), say('A table of the latest orders.')],
  });
  const result = await ask(world);
  assert.equal(world.dataRequests()[0].url, '/$data/Orders?$orderby=OrderDate desc&$top=50&$count=true');
  const query = result.steps.find(s => s.kind === 'query');
  assert.match(query.detail, /50 rows of 4,218,306/);
  const told = JSON.parse(world.modelRequests()[1].body.messages.find(m => m.role === 'tool').content);
  assert.equal(told.total, 4218306);
  assert.equal(told.rows.length, 50);
  assert.ok(!Object.hasOwn(told.rows[0], '@odata.id'));
});

test('an aggregate that returns very many groups is cut for the model, with the instruction to narrow it', async () => {
  const groups = Array.from({ length: 250 }, (_, i) => ({ Customer: `c${i}`, Revenue: i }));
  const world = makeWorld({
    odata: () => json(200, { value: groups }),
    model: [calls(['query_data', { entity: 'Orders', apply: 'groupby((Customer/Name),aggregate(Total with sum as Revenue))' }]), say('ok')],
  });
  await ask(world);
  const told = JSON.parse(world.modelRequests()[1].body.messages.find(m => m.role === 'tool').content);
  assert.equal(told.rows.length, 100);
  assert.equal(told.returned, 250);
  assert.match(told.truncated, /only the first 100 of 250/);
});

test('a board whose table would read every row is refused before it is saved; a paged one is kept', async () => {
  const board = path => [
    { op: 'add', path: '/data', value: { orders: { from: 'odata', path, list: '/value', key: 'Id' } } },
    { op: 'add', path: '/parts/latest', value: { as: 'table', of: 'orders', title: 'Latest orders', pageSize: 50 } },
    { op: 'add', path: '/layout/items/-', value: ['latest', 12] },
  ];
  const unbounded = makeWorld({ model: [calls(['patch_board', { patch: board('/$data/Orders') }]), say('I will page it.')] });
  const refused = await ask(unbounded);
  assert.equal(unbounded.boardWrites().length, 0);
  assert.equal(refused.outcome, 'done');
  assert.equal(refused.steps.find(s => s.kind === 'board').outcome, 'refused');
  assert.match(unbounded.modelRequests()[1].body.messages.find(m => m.role === 'tool').content, /without \$apply/);

  const paged = makeWorld({ model: [calls(['patch_board', { patch: board('/$data/Orders?$orderby=OrderDate desc&$top=50&$count=true') }]), say('Added.')] });
  const kept = await ask(paged);
  assert.equal(paged.boardWrites().length, 1);
  assert.deepEqual(kept.changed, { latest: 'new' });
});

test('arguments of query_data are checked: unknown names, a $top that is not a number, a path that is not an entity', async () => {
  const world = makeWorld({
    model: [
      calls(['query_data', { entity: 'Orders', url: '/$data/Orders' }], ['query_data', { entity: 'Orders/../Secrets', top: 5 }], ['query_data', { entity: 'Orders', top: '50' }]),
      say('I will fix them.'),
    ],
  });
  const result = await ask(world);
  assert.equal(world.dataRequests().length, 0);
  const replies = world.modelRequests()[1].body.messages.filter(m => m.role === 'tool').map(m => m.content);
  assert.match(replies[0], /unknown argument \\"url\\"/);
  assert.match(replies[1], /entity must be an entity set name/);
  assert.match(replies[2], /top must be a whole number/);
  assert.deepEqual(result.steps.filter(s => s.kind === 'query').map(s => s.state), ['error', 'error', 'error']);
});

// ---------------------------------------------------------------- reads written down and read back

test('a field the $compute option gives is a name the read may use; what it computes from is still checked', () => {
  // The host takes $compute as a query option of its own as well as inside $apply.
  const query = parseODataUrl('/$data/Orders?$compute=year(OrderedAt) mul 100 add month(OrderedAt) as YM&$select=YM,Quantity&$orderby=YM&$top=5');
  assert.equal(query.compute, 'year(OrderedAt) mul 100 add month(OrderedAt) as YM');
  assert.equal(permissionProblem(WIDE, query), undefined);
  assert.equal(permissionProblem(WIDE, parseODataUrl('/$data/Orders?$compute=year(Shipped) as Y&$select=Y&$top=5')).field, 'Orders.Shipped');
});

test('a board path written with percent-escapes is read the way the host reads it: an alias stays an alias', () => {
  // The host decodes the query string before OData parses it, so a model that escapes the spaces still gets its rows. The checks
  // before a save have to read the same expression, or they refuse a read the host answers.
  const written = '/$data/Orders?%24apply=compute(year(OrderedAt)%20mul%20100%20add%20month(OrderedAt)%20as%20YM)/groupby((YM),aggregate(Quantity%20with%20sum%20as%20Total))&$orderby=YM+desc&$filter=CustomerName%20eq%20%27A%26B%27';
  const query = parseODataUrl(written);
  assert.equal(query.apply, 'compute(year(OrderedAt) mul 100 add month(OrderedAt) as YM)/groupby((YM),aggregate(Quantity with sum as Total))');
  assert.equal(query.orderby, 'YM desc', 'a plus in a query string is a space, as the host reads it');
  assert.equal(query.filter, "CustomerName eq 'A&B'");
  assert.equal(permissionProblem(WIDE, query), undefined);
  assert.equal(parseODataUrl('/$data/Orders?$filter=Name%20eq%20%ZZ').filter, 'Name%20eq%20%ZZ', 'a broken escape is left as written');
  const built = buildODataUrl({ entity: 'Orders', filter: "Name eq 'A&B' and Total gt 1+1" });
  assert.equal(parseODataUrl(built).filter, "Name eq 'A&B' and Total gt 1+1", 'what buildODataUrl escapes comes back as it was');
});

test('a read built from arguments and the same read parsed from a board path are one query', () => {
  const query = { entity: 'Orders', apply: 'groupby((Region/Name),aggregate(Total with sum as Revenue))', orderby: 'Revenue desc', top: 5, count: true };
  const url = buildODataUrl(query);
  assert.equal(url, '/$data/Orders?$apply=groupby((Region/Name),aggregate(Total with sum as Revenue))&$orderby=Revenue desc&$top=5&$count=true');
  assert.deepEqual(parseODataUrl(url), { ...query, topText: '5' });
  assert.equal(parseODataUrl('/elsewhere/Orders'), undefined);
  assert.equal(buildODataUrl({ entity: 'Orders', filter: 'Name eq \'A&B\' and Total gt 1+1' }), "/$data/Orders?$filter=Name eq 'A%26B' and Total gt 1%2B1");
});

test('a «did you mean» comes from the closest name, and from nothing when nothing is near', () => {
  assert.equal(closest('NetTotal', ['Id', 'OrderDate', 'Total']), 'Total');
  assert.equal(closest('chart.lines', ['chart.bar', 'chart.line', 'chart.pie']), 'chart.line');
  assert.equal(closest('zzzzzzzz', ['Id', 'Total']), undefined);
});

test('the filter of a board is carried in each read: the diff marks every tile that reads it', async () => {
  const world = makeWorld({ model: [calls(['patch_board', { patch: FIRST_PATCH }]), say('Built.'), calls(['patch_board', { patch: [
    { op: 'replace', path: '/data/kpi/path', value: "/$data/Orders?$apply=filter(Status eq 'Paid')/aggregate(Total with sum as Revenue)" },
    { op: 'replace', path: '/data/monthly/path', value: "/$data/Orders?$apply=filter(Status eq 'Paid')/groupby((OrderDate),aggregate(Total with sum as Revenue))" },
  ] }]), say('Paid orders only.')] });
  const rec = recorder();
  const assistant = createAssistant(world.assistantDeps({ emit: rec.emit }));
  await assistant.send('Build.');
  const second = await assistant.send('Only paid orders.');
  assert.equal(second.outcome, 'done');
  assert.deepEqual(second.changed, { revenue: 'edited', trend: 'edited' });
  assert.equal(second.revision.to, 2);
});

// ---------------------------------------------------------------- the catalog reads, and the tools that are offered

test('every step that says it read the catalog sent one request, and a query never runs on a catalog nobody read', async () => {
  const world = makeWorld({
    model: [
      calls(['query_data', { entity: 'Orders', top: 5 }], ['read_catalog', {}]), // the query comes first: the loop reads the catalog before it
      calls(['read_catalog', {}], ['query_data', { entity: 'Orders', top: 5 }]),
      say('Done.'),
    ],
  });
  const assistant = createAssistant(world.assistantDeps());
  const result = await assistant.send('Look.');
  const catalogSteps = result.steps.filter(s => s.kind === 'catalog');
  assert.equal(catalogSteps.length, 3); // one the loop added, two the model asked for
  assert.equal(world.requests.filter(r => r.url === '/uboard/catalog').length, catalogSteps.length);
  assert.deepEqual(result.steps.map(s => s.kind), ['catalog', 'query', 'catalog', 'catalog', 'query']);
  assert.equal(world.dataRequests().length, 2);
});

test('edit_text is not offered: a read\'s path cannot be changed behind the read rules', async () => {
  const world = makeWorld({ model: [say('Hi.')] });
  await createAssistant(world.assistantDeps()).send('Hi');
  const names = world.modelRequests()[0].body.tools.map(tool => tool.function.name).sort();
  assert.deepEqual(names, ['describe', 'get_board', 'patch_board', 'query_data', 'read_catalog', 'validate']);
});

test('an entity the host lists as not readable is not one to read', () => {
  const closed = { entities: [{ name: 'Salaries', readable: false, properties: [{ name: 'Amount', type: 'decimal', nullable: false, readable: true }], links: [] }, ...CATALOG.entities] };
  const problem = permissionProblem(closed, { entity: 'Salaries', top: 5 });
  assert.equal(problem.reason, 'entity-absent');
  assert.ok(problem.alternatives.includes('Orders') && !problem.alternatives.includes('Salaries'));
});

test('a board that already exists on the host answers the first save with 409 and its own board: a conflict, not a failure', async () => {
  const world = makeWorld({ model: [calls(['patch_board', { patch: FIRST_PATCH }]), say('unreachable')] });
  world.host.revision = 3; // somebody made the board while this page believed there was none
  const result = await ask(world, 'Build it.');
  assert.equal(result.failure.kind, 'conflict');
  assert.equal(result.failure.serverRevision, 3);
  assert.match(result.steps.find(s => s.kind === 'board').raw, /^POST \/uboard\/boards\/revenue\?name=Revenue%20overview → 409 Conflict$/);
});

// ---------------------------------------------------------------- a guessed field: what is offered instead

/** A wide entity whose first fields have nothing to do with what a model tends to guess. */
const WIDE = {
  entities: [{
    name: 'Orders',
    properties: ['CustomerId', 'ConsumerName', 'ConsumerId', 'ConsumerIdentityKey', 'AgentId', 'CustomerName', 'OrderedAt',
      'ProductionState', 'PaymentStatus', 'Quantity'].map(name => ({ name, type: 'text', nullable: false, readable: true })),
    links: [],
  }],
};
const offered = field => permissionProblem(WIDE, { entity: 'Orders', select: [field], top: 5 });

test('a guessed field is answered with the fields whose names are near it, not the first ones of the entity', () => {
  const status = offered('Status');
  assert.equal(status.reason, 'absent');
  assert.deepEqual(status.alternatives.slice(0, 2), ['Orders.PaymentStatus', 'Orders.ProductionState']);
  assert.ok(!status.alternatives.includes('Orders.CustomerId'));

  const name = offered('EnterpriseName');
  assert.deepEqual(new Set(name.alternatives.slice(0, 2)), new Set(['Orders.ConsumerName', 'Orders.CustomerName']));
  assert.ok(!name.alternatives.includes('Orders.AgentId'));
});

test('a guess near no field offers none and says where the names are', async () => {
  const problem = offered('M');
  assert.deepEqual(problem.alternatives, []);
  assert.match(problem.hint, /catalog/);

  const guess = calls(['query_data', { entity: 'Orders', select: ['M'], top: 10 }]);
  const world = makeWorld({ catalog: WIDE, model: [guess, guess] });
  const result = await ask(world);
  assert.match(toolAnswers(world).at(-1).hint, /catalog/);
  assert.equal(result.failure.kind, 'permission');
  assert.doesNotMatch(result.reply, /You can ask me for/);
  assert.match(result.reply, /catalog/);
});

// ---------------------------------------------------------------- reads the server would refuse in words that do not help

// What the host answered to each of these, asked directly: the first list with 200, the second with 400 or 403.
const SUM = 'aggregate(Total with sum as T)';
const BY_STATUS = `groupby((Status),${SUM})`;
const TWO_STEPS = `groupby((Status,Region/Name),${SUM})/aggregate(T with max as M)`;

test('beside $apply, a read may use what its groups hold: a key, a key behind a link, a name it gave', () => {
  for (const query of [
    { apply: BY_STATUS, filter: 'T gt 100' },
    { apply: BY_STATUS, filter: "Status eq 'paid'" },
    { apply: BY_STATUS, orderby: 'T desc', select: ['Status', 'T'] },
    { apply: `groupby((Customer/Segment),${SUM})`, filter: "Customer/Segment eq 'a/b (c)'", orderby: 'Customer/Segment' },
    { apply: `filter(Customer/Segment eq 'a/b')/${SUM}` },
    { apply: `${BY_STATUS}/filter(T gt 20000)`, orderby: 'T' },
    { apply: `${BY_STATUS}/compute(T div 2 as H)`, filter: 'H gt 1 and T gt 1' },
    { apply: 'groupby((Status))', filter: "Status eq 'paid'" },
    { apply: TWO_STEPS, filter: 'M gt 1' },
    { apply: 'compute(year(OrderDate) as Y)/groupby((Y),aggregate($count as N))', filter: 'Y eq 2026' },
    { filter: "Status eq 'paid'", top: 5 },
  ]) assert.equal(afterApplyProblem({ entity: 'Orders', ...query }), undefined, JSON.stringify(query));
});

test('beside $apply, a read that uses anything else is refused, and a filter is given back in its place', () => {
  for (const query of [
    { apply: BY_STATUS, orderby: 'OrderDate' },
    { apply: BY_STATUS, orderby: 'Total' },
    { apply: SUM, select: ['Id'] },
    { apply: `groupby((Customer/Segment),${SUM})`, select: ['Customer', 'T'] },
    { apply: SUM, expand: [{ link: 'Customer' }] },
    { apply: 'groupby((Status))', filter: "Region/Name eq 'East'" },
    { apply: TWO_STEPS, filter: 'T gt 1' },
    { apply: 'compute(year(OrderDate) as Y)/groupby((Status),aggregate($count as N))', filter: 'Y eq 2026' },
  ]) assert.equal(afterApplyProblem({ entity: 'Orders', ...query })?.rule, 'after-apply', JSON.stringify(query));

  const { message } = afterApplyProblem({ entity: 'Orders', apply: SUM, filter: "Customer/Segment eq 'enterprise'" });
  assert.ok(message.includes(`apply = "filter(Customer/Segment eq 'enterprise')/${SUM}"`), message);
  // A name the steps themselves gave does not exist before them, so that filter is not offered in front.
  assert.doesNotMatch(afterApplyProblem({ entity: 'Orders', apply: TWO_STEPS, filter: 'T gt 1' }).message, /apply = /);
});

test('a way of aggregating the server does not have, and a value in the wrong quotes or none, are not taken for fields', () => {
  for (const method of ['avg', 'count', 'count-distinct'])
    assert.deepEqual([expressionProblem({ apply: `aggregate(Total with ${method} as T)` }).rule, expressionProblem({ apply: `aggregate(Total with ${method} as T)` }).name], ['method', method]);
  for (const method of ['sum', 'min', 'max', 'average', 'countdistinct', 'Own.median'])
    assert.equal(expressionProblem({ apply: `aggregate(Total with ${method} as T)` }), undefined, method);

  assert.equal(expressionProblem({ filter: 'Status eq "paid"' }).rule, 'quotes');
  assert.equal(expressionProblem({ filter: `Status eq 'say "hi"'` }), undefined);
  const bare = filter => literalProblem(CATALOG, { entity: 'Orders', filter });
  assert.match(bare('Region/Name eq East').message, /Region\/Name eq 'East'/);
  for (const filter of ["Status eq 'paid'", 'Total eq Margin', 'Status ne null', 'Customer/Name eq Region/Name', 'Total eq round(Total)', 'OrderDate eq 2026-01-02'])
    assert.equal(bare(filter), undefined, filter);
});

test('a misplaced filter is told to the model before the server is asked, as often as it comes, and the turn goes on', async () => {
  const misplaced = ['query_data', { entity: 'Orders', apply: SUM, filter: "Status eq 'Paid'" }];
  const world = makeWorld({
    model: [calls(misplaced), calls(misplaced), calls(['query_data', { entity: 'Orders', apply: `filter(Status eq 'Paid')/${SUM}` }]), say('Done.')],
  });
  const result = await ask(world);
  assert.equal(result.outcome, 'done');
  assert.equal(world.dataRequests().length, 1);
  const queries = result.steps.filter(step => step.kind === 'query');
  assert.deepEqual(queries.map(step => step.outcome), ['refused', 'refused', null]);
  assert.match(queries[0].detail, /the aggregated rows no longer hold/);
});

test('a hidden field in a misplaced filter still stops the turn as a hidden field', async () => {
  const world = makeWorld({ model: [calls(['read_catalog', {}], ['query_data', { entity: 'Orders', apply: SUM, filter: 'Margin gt 1' }]), say('unreachable')] });
  const result = await ask(world);
  assert.equal(result.outcome, 'blocked');
  assert.equal(result.failure.field, 'Orders.Margin');
  assert.equal(world.dataRequests().length, 0);
});

test('a board read the server would refuse is refused before the board is saved, and the step says which rule', async () => {
  const path = `/$data/Orders?$apply=${SUM}&$filter=Status eq 'Paid'`;
  const world = makeWorld({ model: [calls(['patch_board', { patch: [{ op: 'add', path: '/data', value: { total: { from: 'odata', path } } }] }]), say('I will move the filter.')] });
  const result = await ask(world);
  assert.equal(world.boardWrites().length, 0);
  const step = result.steps.find(s => s.kind === 'board');
  assert.equal(step.outcome, 'refused');
  assert.match(step.detail, /before saving — it uses a field the aggregated rows no longer hold/);
});

test('a name in another case is the field the host takes it for: readable when it is, hidden when it is', async () => {
  const problem = query => permissionProblem(CATALOG, { entity: 'Orders', ...query });
  assert.equal(problem({ apply: 'aggregate(Total with average as A,TOTAL with sum as T)' }), undefined);
  assert.equal(problem({ entity: 'orders', filter: "customer/name eq 'a'", select: ['total'], expand: [{ link: 'region', select: ['name'] }] }), undefined);
  assert.equal(problem({ apply: 'aggregate(MARGIN with sum as M)' }).reason, 'locked');
  assert.equal(problem({ filter: 'customer/EMAIL ne null' }).reason, 'locked');
  assert.equal(problem({ select: ['Totals'] }).reason, 'absent');
  assert.equal(literalProblem(CATALOG, { entity: 'Orders', filter: 'Total eq margin' }), undefined);
  assert.equal(afterApplyProblem({ entity: 'Orders', apply: BY_STATUS, orderby: 'status' }), undefined);

  const world = makeWorld({ model: [calls(['query_data', { entity: 'Orders', apply: 'aggregate(TOTAL with sum as T)' }]), say('Done.')] });
  assert.equal((await ask(world)).outcome, 'done');
  assert.equal(world.dataRequests().length, 1);
});
