import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import type { RunnerControllerRuntime } from "../lib/config/types.ts";
import { deploymentIdentity } from "../lib/infrastructure/deployment-input.ts";
import {
  importedTableGuard,
  importOwnerTag,
} from "../lib/infrastructure/imported-table.ts";

const endpoint = process.env.SCALESET_MINISTACK_ENDPOINT ?? "";
assert.match(endpoint, /^http:\/\/127\.0\.0\.1:[0-9]+$/u);
const region = "ap-southeast-2";
const account = "000000000000";
const name = "imported-ownership";
const template = JSON.parse(
  readFileSync(
    new URL(
      "../../testdata/config/runtime/mixed-ec2-fargate.json",
      import.meta.url,
    ),
    "utf8",
  ),
) as RunnerControllerRuntime;
const runtime: RunnerControllerRuntime = {
  ...template,
  spec: {
    ...template.spec,
    aws: { account, region },
    tracking: { table: { type: "import", name } },
  },
};
function aws(description: string, ...args: string[]) {
  const result = spawnSync(
    "aws",
    [
      "--endpoint-url",
      endpoint,
      "--no-cli-pager",
      "--region",
      region,
      "--output",
      "json",
      ...args,
    ],
    {
      encoding: "utf8",
      timeout: 15000,
      env: {
        PATH: process.env.PATH,
        AWS_CONFIG_FILE: "/dev/null",
        AWS_SHARED_CREDENTIALS_FILE: "/dev/null",
        AWS_EC2_METADATA_DISABLED: "true",
        AWS_ACCESS_KEY_ID: account,
        AWS_SECRET_ACCESS_KEY: "test-only-secret",
      },
    },
  );
  if (result.status !== 0) {
    if (result.stderr.includes("ConditionalCheckFailedException"))
      throw new Error("Claim already held.");
    throw new Error(`Local DynamoDB ${description} failed.`);
  }
  return JSON.parse(result.stdout || "{}") as Record<string, unknown>;
}

test("one conditional claim wins and foreign state survives on the loopback table", () => {
  aws(
    "create",
    "dynamodb",
    "create-table",
    "--table-name",
    name,
    "--attribute-definitions",
    "AttributeName=PK,AttributeType=S",
    "AttributeName=SK,AttributeType=S",
    "--key-schema",
    "AttributeName=PK,KeyType=HASH",
    "AttributeName=SK,KeyType=RANGE",
    "--billing-mode",
    "PAY_PER_REQUEST",
  );
  aws(
    "reserve",
    "dynamodb",
    "tag-resource",
    "--resource-arn",
    `arn:aws:dynamodb:${region}:${account}:table/${name}`,
    "--tags",
    JSON.stringify([
      { Key: importOwnerTag, Value: deploymentIdentity(runtime) },
    ]),
  );
  const stack = `arn:aws:cloudformation:${region}:${account}:stack/runner/`;
  const winner = importedTableGuard(runtime, aws);
  const other = importedTableGuard(runtime, (description, ...args) => {
    if (args[1] === "put-item") winner.claim(stack + "first");
    return aws(description, ...args);
  });
  assert.throws(() => other.claim(stack + "other"), /Claim already held/u);
  winner.claim(stack + "first");
  assert.throws(
    () => other.inspect(stack + "other", "established"),
    /no verified owner/u,
  );

  const row = { PK: { S: "PROFILE#foreign#runner" }, SK: { S: "DEMAND" } };
  aws(
    "add retained row",
    "dynamodb",
    "put-item",
    "--table-name",
    name,
    "--item",
    JSON.stringify(row),
  );
  assert.throws(() => winner.claim(stack + "first"), /already holds state/u);
  const response = aws(
    "retained row",
    "dynamodb",
    "get-item",
    "--table-name",
    name,
    "--key",
    JSON.stringify(row),
    "--consistent-read",
  );
  assert.deepEqual(response.Item, row);
});
