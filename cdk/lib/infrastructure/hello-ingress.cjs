/* eslint-disable @typescript-eslint/no-require-imports -- CloudFormation packages the inline Node.js handler as CommonJS. */
const { createHash, ECDH } = require("node:crypto");

const maximumBodyBytes = 1024;
const lifetimeSeconds = 3600;
const principalPattern =
  /^AROA[A-Z0-9]{1,60}:(i-(?:[a-f0-9]{8}|[a-f0-9]{17})|[a-f0-9]{32})$/;
const helloIssuer = "iam-url-v1";

function canonicalHello(body) {
  if (typeof body !== "string" || Buffer.byteLength(body) > maximumBodyBytes) {
    return null;
  }
  try {
    const { protocolVersion, bootNonce, recipientPublicKey, ...rest } =
      JSON.parse(body);
    if (
      protocolVersion !== 1 ||
      Object.keys(rest).length ||
      !bytes(bootNonce, 32) ||
      !bootNonce.some((value) => value !== 0) ||
      !bytes(recipientPublicKey, 65)
    ) {
      return null;
    }
    const encoded = Buffer.from(recipientPublicKey);
    if (
      encoded[0] !== 4 ||
      !ECDH.convertKey(
        encoded,
        "prime256v1",
        undefined,
        undefined,
        "uncompressed",
      ).equals(encoded)
    ) {
      return null;
    }
    return JSON.stringify({ protocolVersion, bootNonce, recipientPublicKey });
  } catch {
    return null;
  }
}

function bytes(value, length) {
  return (
    Array.isArray(value) &&
    value.length === length &&
    value.every((byte) => Number.isInteger(byte) && byte >= 0 && byte <= 255)
  );
}

function registration({
  read,
  put,
  now = Date.now,
  tableName,
  account,
  partition,
  roleName,
  enabled,
}) {
  const callerPrefix = `arn:${partition}:sts::${account}:assumed-role/${roleName}/`;
  return async (caller, body) => {
    const principal = caller?.userId;
    const identity =
      typeof principal === "string" ? principal.match(principalPattern) : null;
    if (
      !enabled ||
      caller?.accountId !== account ||
      !identity ||
      caller.userArn !== callerPrefix + identity[1]
    ) {
      return { statusCode: 403 };
    }
    const payload = canonicalHello(body);
    if (payload === null) {
      return { statusCode: 400 };
    }

    const key = {
      PK: { S: `HELLO#BROKER#${principal}` },
      SK: { S: "BOOTSTRAP" },
    };
    const digest = createHash("sha256").update(payload).digest("hex");
    const seconds = Math.floor(now() / 1000);
    try {
      const existing = await read({
        TableName: tableName,
        Key: key,
        ConsistentRead: true,
      });
      if (existing.Item) {
        const item = existing.Item;
        const exact =
          item.helloIssuer?.S === helloIssuer &&
          item.awsUserId?.S === principal &&
          item.protocolVersion?.N === "1" &&
          Number(item.expiresAt?.N) > seconds &&
          item.helloSha256?.S === digest &&
          item.payload?.S === payload;
        return exact
          ? { statusCode: 204, validUntil: Number(item.expiresAt.N) * 1000 }
          : { statusCode: 409 };
      }
      await put({
        TableName: tableName,
        Item: {
          ...key,
          awsUserId: { S: principal },
          protocolVersion: { N: "1" },
          helloSha256: { S: digest },
          payload: { S: payload },
          helloIssuer: { S: helloIssuer },
          expiresAt: { N: String(seconds + lifetimeSeconds) },
        },
        ConditionExpression: "attribute_not_exists(PK)",
      });
      return {
        statusCode: 204,
        validUntil: (seconds + lifetimeSeconds) * 1000,
      };
    } catch {
      // An uncertain write can be retried using the same body. Keep SDK errors out of runner responses and logs.
      return { statusCode: 503 };
    }
  };
}

function createHandler(options) {
  const register = registration(options);
  return async (event) => {
    const context = event?.requestContext;
    if (
      event?.version !== "2.0" ||
      event.rawPath !== "/" ||
      event.rawQueryString ||
      context?.http?.method !== "POST" ||
      event.isBase64Encoded !== false
    ) {
      return { statusCode: 400 };
    }
    const { statusCode } = await register(context?.authorizer?.iam, event.body);
    return { statusCode };
  };
}

// Only an authenticated gateway writes the pending item. Decode one insert from
// this profile's stream. Neither request headers nor the body supply identity.
function createStreamHandler(options) {
  const { inbox, stream, update, now = Date.now } = options;
  const register = registration(options);
  return async (event) => {
    const record = event?.Records?.[0];
    const image = record?.dynamodb?.NewImage;
    const userId = image?.principal?.S;
    if (
      !options.enabled ||
      !inbox ||
      !stream ||
      event?.Records?.length !== 1 ||
      record?.eventSourceARN !== stream ||
      record.eventName !== "INSERT" ||
      image?.state?.S !== "pending" ||
      typeof userId !== "string" ||
      !/^AROA[A-Z0-9]{1,60}:[a-f0-9]{32}$/.test(userId) ||
      record.dynamodb.Keys?.principal?.S !== userId
    )
      return;
    const received = Number(image.receivedAt?.N);
    const age = now() - received;
    if (!Number.isSafeInteger(received) || age < -5000 || age >= 25000) return;
    // An event-shaped payload alone cannot authorize a HELLO. Require the exact
    // pending item from the protected inbox, including on source redelivery.
    let item;
    try {
      ({ Item: item } = await options.read({
        TableName: inbox,
        Key: { principal: image.principal },
        ConsistentRead: true,
      }));
    } catch {
      throw new Error("HELLO admission unconfirmed.");
    }
    if (
      item?.state?.S !== "pending" ||
      item.principal?.S !== userId ||
      item.receivedAt?.N !== image.receivedAt.N ||
      !item.userArn?.S ||
      item.userArn.S !== image.userArn?.S ||
      !item.accountId?.S ||
      item.accountId.S !== image.accountId?.S ||
      !item.body?.S ||
      item.body.S !== image.body?.S
    )
      return;
    const body = Buffer.from(item.body.S, "base64").toString("utf8");
    const result = await register(
      {
        accountId: item.accountId?.S,
        userId,
        userArn: item.userArn?.S,
      },
      body,
    );
    if (result.statusCode === 503) {
      // The source can redeliver after an uncertain conditional write.
      throw new Error("HELLO outcome unconfirmed.");
    }
    try {
      await update({
        TableName: inbox,
        Key: { principal: item.principal },
        ConditionExpression:
          "#state = :pending AND receivedAt = :received AND #body = :body AND userArn = :arn AND accountId = :account",
        UpdateExpression: "SET #state = :outcome, validUntil = :until",
        ExpressionAttributeNames: { "#state": "state", "#body": "body" },
        ExpressionAttributeValues: {
          ":pending": { S: "pending" },
          ":received": item.receivedAt,
          ":body": item.body,
          ":arn": item.userArn,
          ":account": item.accountId,
          ":outcome": {
            S: result.statusCode === 204 ? "accepted" : "rejected",
          },
          ":until": { N: String(result.validUntil ?? 0) },
        },
      });
    } catch (error) {
      // An already completed registration must never be changed, including by a duplicate delivery.
      if (error?.name !== "ConditionalCheckFailedException")
        throw new Error("HELLO receipt unconfirmed.");
    }
  };
}

let handler;
exports.createHandler = createHandler;
exports.createStreamHandler = createStreamHandler;
exports.handler = (event) => {
  if (!handler) {
    const {
      DynamoDBClient,
      GetItemCommand,
      PutItemCommand,
      UpdateItemCommand,
    } = require("@aws-sdk/client-dynamodb");
    const client = new DynamoDBClient({ maxAttempts: 1 });
    const create = process.env.HELLO_INBOX
      ? createStreamHandler
      : createHandler;
    handler = create({
      inbox: process.env.HELLO_INBOX,
      stream: process.env.HELLO_STREAM,
      update: (request) => client.send(new UpdateItemCommand(request)),
      read: (request) => client.send(new GetItemCommand(request)),
      put: (request) => client.send(new PutItemCommand(request)),
      tableName: process.env.TRACKING_TABLE,
      account: process.env.BOOTSTRAP_ACCOUNT,
      partition: process.env.BOOTSTRAP_PARTITION,
      roleName: process.env.BOOTSTRAP_ROLE_NAME,
      enabled: process.env.HELLO_ENABLED === "true",
    });
  }
  return handler(event);
};
