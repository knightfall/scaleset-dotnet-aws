import assert from "node:assert/strict";
import { createECDH } from "node:crypto";
import { createRequire } from "node:module";
import { before, test } from "node:test";
import { render } from "velocityjs";
import {
  admissionRequest,
  admissionResponse,
} from "../lib/infrastructure/hello-admission.ts";

const endpoint = process.env.SCALESET_MINISTACK_ENDPOINT ?? "";
assert.match(endpoint, /^http:\/\/127\.0\.0\.1:[0-9]+$/u);
type Item = Record<string, { S?: string; N?: string }>;
type StreamRecord = {
  eventName: string;
  dynamodb: { Keys: Item; NewImage: Item };
};
type Reply = {
  Attributes?: Item;
  Item?: Item;
  __type?: string;
  TableDescription?: { LatestStreamArn?: string };
  StreamDescription?: {
    Shards: { ShardId: string }[];
    LastEvaluatedShardId?: string;
  };
  ShardIterator?: string;
  Records?: StreamRecord[];
};
type Request = Record<string, unknown>;
const { createStreamHandler } = createRequire(import.meta.url)(
  "../lib/infrastructure/hello-ingress.cjs",
) as {
  createStreamHandler: (options: Request) => (input: unknown) => Promise<void>;
};
const account = "111122223333";
const roleName = "no-docker";
const inbox = "hello-admission";
const tableName = "hello-lifecycle";
let stream: string;
const start = Date.UTC(2035, 0, 17);
const util = {
  base64Encode: (value: string) => {
    // API Gateway VTL uses Java String.length(). A JS string exposes a
    // numeric property, so model that method when rendering in velocityjs.
    const encoded = Buffer.from(value).toString("base64");
    return { length: () => encoded.length, toString: () => encoded };
  },
  parseJson: JSON.parse,
};

async function database(
  action: string,
  request: Request,
  service = "DynamoDB",
): Promise<Reply> {
  const response = await fetch(endpoint, {
    method: "POST",
    redirect: "error",
    headers: {
      "Content-Type": "application/x-amz-json-1.0",
      "X-Amz-Target": service + "_20120810." + action,
    },
    body: JSON.stringify(request),
  });
  const reply = (await response.json()) as Reply;
  if (!response.ok) {
    if (reply.__type?.endsWith("ConditionalCheckFailedException")) {
      throw Object.assign(new Error("conditional write refused"), {
        name: "ConditionalCheckFailedException",
      });
    }
    throw new Error(
      `Loopback ${action} failed (${response.status}, ${reply.__type}).`,
    );
  }
  return reply;
}

function submission(index: number, now: number, key = index) {
  const session = index.toString(16).padStart(32, "0");
  const point = createECDH("prime256v1");
  point.setPrivateKey(Buffer.from([key]));
  const body = JSON.stringify({
    protocolVersion: 1,
    bootNonce: Array(32).fill(key),
    recipientPublicKey: [...point.getPublicKey()],
  });
  const identity = {
    accountId: account,
    caller: `AROATESTROLE:${session}`,
    userArn: `arn:aws:sts::${account}:assumed-role/${roleName}/${session}`,
  };
  return mapRequest(body, identity, now);
}

function mapRequest(
  body: string,
  identity: Record<string, string>,
  now: number,
) {
  return JSON.parse(
    render(admissionRequest(inbox), {
      context: { identity, requestTimeEpoch: now },
      input: { body },
      util,
    }),
  ) as Request;
}

function status(reply: Reply, now: number) {
  const responseOverride = { status: 503 };
  const input = {
    path: (path: string) =>
      path === "$.Attributes" ? reply.Attributes : reply.__type,
  };
  assert.equal(
    render(admissionResponse, {
      context: { responseOverride, requestTimeEpoch: now },
      input,
      util,
    }).trim(),
    "",
  );
  return responseOverride.status;
}

test("the mapping takes identity only from the gateway and confirms only a live receipt", () => {
  const principal = "AROATESTROLE:" + "a".repeat(32);
  const identity = {
    caller: principal,
    accountId: account,
    userArn:
      "arn:aws:sts::" + account + ":assumed-role/no-docker/" + "a".repeat(32),
  };
  const body = JSON.stringify({
    caller: "other",
    state: "accepted",
    validUntil: start + 5000,
  });
  for (const key of Object.keys(identity)) {
    assert.deepEqual(mapRequest(body, { ...identity, [key]: "" }, start), {});
  }
  assert.deepEqual(mapRequest("x".repeat(2048), identity, start), {});
  const request = mapRequest(body, identity, start);
  assert.deepEqual(request.Key, { principal: { S: principal } });
  const values = request.ExpressionAttributeValues as Item;
  assert.equal(values[":pending"].S, "pending");
  assert.equal(values[":ttl"].N, String(start / 1000 + 172800));
  assert.equal(
    Buffer.from(values[":body"].S!, "base64").toString("utf8"),
    body,
  );
  assert.equal(status({}, start), 503);
  assert.equal(
    status({ Attributes: { state: { S: "accepted" } } }, start),
    503,
  );
  assert.equal(
    status({ Attributes: { state: { S: "rejected" } } }, start),
    409,
  );
});

function insert(item: Item) {
  return {
    Records: [
      {
        eventSourceARN: stream,
        eventName: "INSERT",
        dynamodb: { Keys: { principal: item.principal }, NewImage: item },
      },
    ],
  };
}

before(async () => {
  for (const [TableName, keys] of [
    [inbox, ["principal"]],
    [tableName, ["PK", "SK"]],
  ] as const) {
    const reply = await database("CreateTable", {
      TableName,
      ...(TableName === inbox
        ? {
            StreamSpecification: {
              StreamEnabled: true,
              StreamViewType: "NEW_IMAGE",
            },
          }
        : {}),
      BillingMode: "PAY_PER_REQUEST",
      AttributeDefinitions: keys.map((AttributeName) => ({
        AttributeName,
        AttributeType: "S",
      })),
      KeySchema: keys.map((AttributeName, index) => ({
        AttributeName,
        KeyType: index ? "RANGE" : "HASH",
      })),
    });
    if (TableName === inbox) {
      assert.ok(reply.TableDescription?.LatestStreamArn);
      stream = reply.TableDescription.LatestStreamArn;
    }
  }
});

// Read the small loopback stream from its beginning. Only Lambda filtering
// and one-record delivery are simulated in the burst test.
async function streamRecords(items: Item[]) {
  const expected = new Set(items.map((item) => item.principal.S));
  const service = "DynamoDBStreams";
  const { StreamDescription } = await database(
    "DescribeStream",
    { StreamArn: stream },
    service,
  );
  assert.ok(StreamDescription?.Shards.length);
  assert.ok(!StreamDescription.LastEvaluatedShardId);
  const records: StreamRecord[] = [];
  for (const { ShardId } of StreamDescription.Shards) {
    const { ShardIterator } = await database(
      "GetShardIterator",
      {
        StreamArn: stream,
        ShardId,
        ShardIteratorType: "TRIM_HORIZON",
      },
      service,
    );
    assert.ok(ShardIterator);
    const { Records } = await database(
      "GetRecords",
      { ShardIterator, Limit: 100 },
      service,
    );
    assert.ok(Records && Records.length < 100);
    records.push(
      ...Records.filter((row) => expected.has(row.dynamodb.Keys.principal.S)),
    );
  }
  return records;
}

async function firstDeliveries(items: Item[]) {
  const records = await streamRecords(items);
  assert.equal(records.length, items.length);
  return items.map((item) => {
    const record = records.find(
      (row) => row.dynamodb.Keys.principal.S === item.principal.S,
    );
    assert.ok(record);
    assert.equal(record.eventName, "INSERT");
    assert.deepEqual(record.dynamodb.NewImage, item);
    assert.equal(record.dynamodb.NewImage.state.S, "pending");
    return { Records: [{ ...record, eventSourceARN: stream }] };
  });
}

const brokerOptions = {
  inbox,
  get stream() {
    return stream;
  },
  tableName,
  account,
  roleName,
  partition: "aws",
  enabled: true,
  now: () => start,
  read: (request: Request) => database("GetItem", request),
  update: (request: Request) => database("UpdateItem", request),
};

test(
  "ten tasks share one profile while one task keeps retrying HELLO",
  { timeout: 60000 },
  async () => {
    let now = start;
    const entered = Promise.withResolvers<void>();
    const release = Promise.withResolvers<void>();
    let writes = 0;
    const broker = createStreamHandler({
      ...brokerOptions,
      now: () => now,
      put: async (request: Request) => {
        writes++;
        if (writes === 1) {
          entered.resolve();
          await release.promise;
        }
        await database("PutItem", request);
      },
    });
    async function submit(id: number) {
      const reply = await database("UpdateItem", submission(id, now));
      assert.ok(reply.Attributes);
      return reply.Attributes;
    }
    const initial = await submit(1);
    assert.equal(status({ Attributes: initial }, now), 202);
    const [first] = await firstDeliveries([initial]);
    const held = broker(first);
    try {
      await Promise.race([
        entered.promise,
        held.then(() => assert.fail("broker skipped the first registration")),
      ]);
      const peers = await Promise.all(
        Array.from({ length: 9 }, (_, index) => submit(index + 2)),
      );
      const registrations = (await firstDeliveries(peers)).map(broker);
      for (let tick = 1; tick <= 40; tick++) {
        now = start + tick * 50;
        assert.deepEqual(await submit(1), initial);
      }
      await Promise.all(registrations);
      for (let id = 2; id <= 10; id++) {
        const receipt = await submit(id);
        assert.equal(status({ Attributes: receipt }, now), 204);
        assert.equal(
          receipt.principal.S,
          `AROATESTROLE:${id.toString(16).padStart(32, "0")}`,
        );
        assert.deepEqual(await submit(id), receipt);
      }
      const observed = await streamRecords([initial, ...peers]);
      const pending = observed.filter(
        ({ dynamodb }) => dynamodb.NewImage.state.S === "pending",
      );
      assert.equal(pending.length, 10);
      assert.ok(pending.every((record) => record.eventName === "INSERT"));
      assert.equal(observed.length, 19); // ten registrations and nine receipts
      assert.ok(now - start < 25000);
      assert.equal(status({ Attributes: await submit(1) }, now), 202);
      await assert.rejects(database("UpdateItem", submission(2, now, 11)), {
        name: "ConditionalCheckFailedException",
      });
      assert.equal(
        status(
          {
            __type:
              "com.amazonaws.dynamodb.v20120810#ConditionalCheckFailedException",
          },
          now,
        ),
        409,
      );
      assert.equal(
        status({ __type: "ProvisionedThroughputExceededException" }, now),
        503,
      );
    } finally {
      release.resolve();
      await held;
    }
    const accepted = await submit(1);
    assert.equal(status({ Attributes: accepted }, now), 204);
    now += 5000;
    await broker(first);
    assert.deepEqual(await submit(1), accepted);
    assert.deepEqual(
      (await streamRecords([initial])).map((record) => record.eventName),
      ["INSERT", "MODIFY"],
    );
    assert.equal(writes, 10);
    assert.equal(
      status({ Attributes: accepted }, Number(accepted.validUntil.N)),
      409,
    );
  },
);

test("redelivery reconciles a lost HELLO write and a lost receipt without extending either expiry", async () => {
  let now = start;
  const submit = async () => {
    const reply = await database("UpdateItem", submission(11, now));
    assert.ok(reply.Attributes);
    return reply.Attributes;
  };
  const [initial, retry] = await Promise.all([submit(), submit()]);
  assert.deepEqual(initial, retry);
  let puts = 0;
  let updates = 0;
  const broker = createStreamHandler({
    ...brokerOptions,
    now: () => now,
    put: async (request: Request) => {
      puts++;
      await database("PutItem", request);
      throw new Error("private write diagnostics");
    },
    update: async (request: Request) => {
      updates++;
      await database("UpdateItem", request);
      throw new Error("private receipt diagnostics");
    },
  });
  await assert.rejects(broker(insert(initial)), {
    message: "HELLO outcome unconfirmed.",
  });
  now += 1000;
  assert.deepEqual(await submit(), initial);
  await assert.rejects(broker(insert(initial)), {
    message: "HELLO receipt unconfirmed.",
  });
  now += 1000;
  const receipt = await submit();
  assert.equal(status({ Attributes: receipt }, now), 204);
  assert.equal(receipt.validUntil.N, String(start + 3600000));
  assert.equal(receipt.expiresAt.N, initial.expiresAt.N);
  await broker(insert(initial));
  assert.deepEqual(await submit(), receipt);
  assert.deepEqual({ puts, updates }, { puts: 1, updates: 1 });
});

test("stream delivery must match this task’s pending row and the registration window", async () => {
  const { Attributes: pending } = await database(
    "UpdateItem",
    submission(12, start),
  );
  assert.ok(pending);
  let now = start;
  let reads = 0;
  let writes = 0;
  const write = () => {
    writes++;
  };
  const broker = createStreamHandler({
    ...brokerOptions,
    now: () => now,
    read: (request: Request) => {
      reads++;
      return brokerOptions.read(request);
    },
    put: write,
    update: write,
  });
  const event = insert(pending);
  const [record] = event.Records;
  const changes: Item[] = [
    { state: { S: "accepted" } },
    { principal: { S: "AROATESTROLE:i-12345678" } },
    { receivedAt: { N: String(start + 5001) } },
    { receivedAt: { N: "invalid" } },
  ];
  for (const candidate of [
    { ...record, eventName: "MODIFY" },
    { ...record, eventSourceARN: stream + "-other" },
    { ...record, dynamodb: { ...record.dynamodb, Keys: {} } },
    ...changes.map((changes) => insert({ ...pending, ...changes }).Records[0]),
  ])
    await broker({ Records: [candidate] });
  await broker({ Records: [record, record] });
  now += 25000;
  await broker(event);
  assert.equal(reads, 0);
  now = start;
  await broker(
    insert({ ...pending, body: { S: Buffer.from("{}").toString("base64") } }),
  );
  await broker(
    insert({ ...pending, principal: { S: "AROATESTROLE:" + "a".repeat(32) } }),
  );
  assert.equal(reads, 2);
  assert.equal(writes, 0);
  await assert.rejects(
    createStreamHandler({
      ...brokerOptions,
      read: () => {
        throw new Error("private details");
      },
      put: write,
    })(event),
    { message: "HELLO admission unconfirmed." },
  );
  assert.equal(writes, 0);
});

test("a wrong role, wrong account or caller-supplied identity cannot create a HELLO", async () => {
  const { Attributes: original } = await database(
    "UpdateItem",
    submission(13, start),
  );
  assert.ok(original);
  const body = JSON.parse(
    Buffer.from(original.body.S!, "base64").toString("utf8"),
  );
  const changes: Item[] = [
    { userArn: { S: original.userArn.S!.replace("/no-docker/", "/other/") } },
    { accountId: { S: "111122229999" } },
    {
      body: {
        S: Buffer.from(
          JSON.stringify({ ...body, awsUserId: "other" }),
        ).toString("base64"),
      },
    },
  ];
  for (const change of changes) {
    const item = { ...original, ...change };
    const touched: string[] = [];
    const broker = createStreamHandler({
      ...brokerOptions,
      read: (request: Request) => {
        touched.push(String(request.TableName));
        return { Item: item };
      },
      put: () => touched.push("HELLO"),
      update: (request: Request) => {
        const values = request.ExpressionAttributeValues as Item;
        touched.push(values[":outcome"].S!);
      },
    });
    await broker(insert(item));
    assert.deepEqual(touched, [inbox, "rejected"]);
  }
});
