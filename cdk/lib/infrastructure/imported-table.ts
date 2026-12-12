import { isDeepStrictEqual } from "node:util";
import type { RunnerControllerRuntime } from "../config/types.ts";
import { awsPartition } from "../config/semantics.ts";
import { deploymentIdentity, trackingTableName } from "./deployment-input.ts";

export const importOwnerTag = "scaleset-aws:import-owner";
export const managedTableTag = "scaleset-aws:managed-stack";
const key = { PK: { S: "CONTROL#TABLE" }, SK: { S: "OWNER" } };
const tableIdPattern = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/u;
type Properties = Record<string, unknown>;
type Lookup = (description: string, ...args: string[]) => Properties;

function record(value: unknown): Properties {
  if (!value || typeof value !== "object" || Array.isArray(value))
    throw new Error("Missing or invalid imported table evidence.");
  return value as Properties;
}

// The operator reserves an otherwise unallocated table. The tag limits the
// controller grant. A conditional item binds exactly one physical stack.
export function importedTableGuard(
  runtime: RunnerControllerRuntime,
  lookup: Lookup,
  recordedId?: string,
) {
  const { account, region } = runtime.spec.aws;
  const identity = deploymentIdentity(runtime);
  const table = trackingTableName(runtime);
  const arn = `arn:${awsPartition(region)}:dynamodb:${region}:${account}:table/${table}`;
  let expectedId = recordedId;
  const request = (operation: string, ...args: string[]) =>
    lookup(
      `Imported table ${operation}`,
      "dynamodb",
      operation,
      "--table-name",
      table,
      ...args,
    );

  function identify() {
    const info = record(request("describe-table").Table);
    const id = info.TableId;
    if (
      info.TableName !== table ||
      info.TableArn !== arn ||
      info.TableStatus !== "ACTIVE" ||
      typeof id !== "string" ||
      !tableIdPattern.test(id) ||
      (expectedId !== undefined && expectedId !== id) ||
      info.GlobalTableVersion !== undefined ||
      (info.Replicas !== undefined && !isDeepStrictEqual(info.Replicas, []))
    ) {
      throw new Error(
        "Require the same active single-Region imported table in the deployment account.",
      );
    }
    const tags = lookup(
      "Imported table reservation",
      "dynamodb",
      "list-tags-of-resource",
      "--resource-arn",
      arn,
      "--no-paginate",
    );
    if (
      tags.NextToken !== undefined ||
      !Array.isArray(tags.Tags) ||
      !isDeepStrictEqual(
        tags.Tags.map(record).filter(
          ({ Key }) =>
            typeof Key !== "string" ||
            [importOwnerTag, managedTableTag].includes(Key.toLowerCase()),
        ),
        [{ Key: importOwnerTag, Value: identity }],
      )
    ) {
      throw new Error(
        "The imported table lacks an exclusive deployment reservation.",
      );
    }
    expectedId = id;
    return id;
  }

  function owner(stackId: string, tableId: string) {
    return {
      ...key,
      deployment: { S: identity },
      stackId: { S: stackId },
      tableId: { S: tableId },
    };
  }

  function inspect(
    stackId: string | undefined,
    phase: "initial" | "claimed" | "established",
  ) {
    const tableId = identify();
    const read = request(
      "get-item",
      "--key",
      JSON.stringify(key),
      "--consistent-read",
      "--return-consumed-capacity",
      "TOTAL",
    );
    const claimed = read.Item !== undefined;
    if (
      record(read.ConsumedCapacity).TableName !== table ||
      (claimed
        ? !stackId || !isDeepStrictEqual(read.Item, owner(stackId, tableId))
        : phase !== "initial")
    ) {
      throw new Error(
        "The imported table has no verified owner for this stack.",
      );
    }
    if (phase !== "established") {
      // Count the entire table or stop at the first extra item. A truncated
      // page never proves emptiness. Never fetch or print lifecycle payloads.
      const scan = request(
        "scan",
        "--consistent-read",
        "--select",
        "COUNT",
        "--limit",
        "2",
        "--no-paginate",
      );
      const expected = claimed ? 1 : 0;
      if (
        scan.Count !== expected ||
        scan.ScannedCount !== expected ||
        scan.LastEvaluatedKey !== undefined
      ) {
        throw new Error(
          "The imported table already holds state or its contents are uncertain.",
        );
      }
    }
    return { tableId, claimed };
  }

  function claim(stackId: string) {
    const { tableId, claimed } = inspect(stackId, "initial");
    if (!claimed) {
      request(
        "put-item",
        "--item",
        JSON.stringify(owner(stackId, tableId)),
        "--condition-expression",
        "attribute_not_exists(PK)",
        "--return-consumed-capacity",
        "TOTAL",
      );
      inspect(stackId, "claimed");
    }
  }
  return { inspect, claim };
}
