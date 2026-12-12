import { CfnOutput, Duration, RemovalPolicy, Stack, Tags } from "aws-cdk-lib";
import * as gateway from "aws-cdk-lib/aws-apigateway";
import * as dynamodb from "aws-cdk-lib/aws-dynamodb";
import * as iam from "aws-cdk-lib/aws-iam";
import * as lambda from "aws-cdk-lib/aws-lambda";
import type { Construct } from "constructs";
import { admissionRequest, admissionResponse } from "./hello-admission.ts";
import { managedTableTag } from "./imported-table.ts";

export const fargateHelloProtocol = "iam-api-stream-v1";

function admissionIntegration(
  scope: Construct,
  id: string,
  broker: lambda.Function,
  concurrency: number,
) {
  const inbox = new dynamodb.Table(scope, `${id}HelloInbox`, {
    partitionKey: { name: "principal", type: dynamodb.AttributeType.STRING },
    billingMode: dynamodb.BillingMode.PAY_PER_REQUEST,
    encryption: dynamodb.TableEncryption.AWS_MANAGED,
    stream: dynamodb.StreamViewType.NEW_IMAGE,
    timeToLiveAttribute: "expiresAt",
    removalPolicy: RemovalPolicy.RETAIN,
  });
  Tags.of(inbox).add(managedTableTag, Stack.of(scope).stackId);
  const writer = new iam.Role(scope, `${id}HelloWriter`, {
    assumedBy: new iam.ServicePrincipal("apigateway.amazonaws.com"),
  });
  // Keep the role independent of the table so its ARN can protect the inbox.
  const submit = new iam.Policy(scope, `${id}HelloSubmit`, {
    roles: [writer],
    statements: [
      new iam.PolicyStatement({
        actions: ["dynamodb:UpdateItem"],
        resources: [inbox.tableArn],
      }),
    ],
  });
  inbox.addToResourcePolicy(
    new iam.PolicyStatement({
      effect: iam.Effect.DENY,
      principals: [new iam.AnyPrincipal()],
      actions: [
        "dynamodb:PutItem",
        "dynamodb:UpdateItem",
        "dynamodb:DeleteItem",
        "dynamodb:BatchWriteItem",
        "dynamodb:PartiQLInsert",
        "dynamodb:PartiQLUpdate",
        "dynamodb:PartiQLDelete",
      ],
      resources: ["*"],
      conditions: {
        ArnNotEquals: {
          "aws:PrincipalArn": [writer.roleArn, broker.role!.roleArn],
        },
      },
    }),
  );
  broker.addEnvironment("HELLO_INBOX", inbox.tableName);
  broker.addEnvironment("HELLO_STREAM", inbox.tableStreamArn!);
  broker.addToRolePolicy(
    new iam.PolicyStatement({
      actions: ["dynamodb:GetItem", "dynamodb:UpdateItem"],
      resources: [inbox.tableArn],
    }),
  );
  const read = inbox.grantStreamRead(broker);
  const source = broker.addEventSourceMapping("PendingRegistrations", {
    eventSourceArn: inbox.tableStreamArn,
    startingPosition: lambda.StartingPosition.TRIM_HORIZON,
    batchSize: 1,
    parallelizationFactor: Math.min(concurrency, 10),
    retryAttempts: 2,
    maxRecordAge: Duration.minutes(1),
    filters: [
      lambda.FilterCriteria.filter({
        dynamodb: { NewImage: { state: { S: ["pending"] } } },
      }),
    ],
  });
  read.applyBefore(source);

  const integration = new gateway.AwsIntegration({
    service: "dynamodb",
    action: "UpdateItem",
    options: {
      credentialsRole: writer,
      passthroughBehavior: gateway.PassthroughBehavior.NEVER,
      requestTemplates: {
        "application/json": admissionRequest(inbox.tableName),
      },
      integrationResponses: [
        {
          // API Gateway keys integration responses by method status. A missing
          // or unrecognized DynamoDB response must never confirm registration.
          statusCode: "503",
          responseTemplates: { "application/json": admissionResponse },
        },
      ],
    },
  });
  return { integration, source, inbox, submit };
}

export function fargateHello(
  scope: Construct,
  id: string,
  role: iam.IRole,
  broker: lambda.Function,
  concurrency: number,
) {
  const api = new gateway.RestApi(scope, `${id}HelloApi`, {
    cloudWatchRole: false,
    endpointTypes: [gateway.EndpointType.REGIONAL],
    deployOptions: { stageName: "v1", dataTraceEnabled: false },
    policy: new iam.PolicyDocument({
      statements: [
        new iam.PolicyStatement({
          effect: iam.Effect.DENY,
          principals: [new iam.AnyPrincipal()],
          actions: ["execute-api:Invoke"],
          resources: ["execute-api:/*"],
          conditions: { ArnNotEquals: { "aws:PrincipalArn": role.roleArn } },
        }),
      ],
    }),
  });
  const active =
    concurrency > 0
      ? admissionIntegration(scope, id, broker, concurrency)
      : undefined;
  const endpoint = api.root.addResource("hello");
  endpoint.addMethod(
    "POST",
    active?.integration ??
      new gateway.MockIntegration({
        requestTemplates: { "application/json": '{"statusCode":403}' },
        integrationResponses: [{ statusCode: "403" }],
        passthroughBehavior: gateway.PassthroughBehavior.NEVER,
      }),
    {
      authorizationType: gateway.AuthorizationType.IAM,
      methodResponses: ["202", "204", "403", "409", "503"].map(
        (statusCode) => ({ statusCode }),
      ),
    },
  );
  new CfnOutput(scope, `${id}HelloUrl`, {
    value: api.urlForPath("/hello"),
    description: `HELLO ingress for ${role.roleArn}`,
  });
  if (!active) return { dependencies: [], statements: [] };
  return {
    dependencies: [broker, active.source, active.submit, api.deploymentStage],
    statements: [
      new iam.PolicyStatement({
        actions: ["execute-api:Invoke"],
        resources: [api.arnForExecuteApi("POST", "/hello", "v1")],
      }),
      new iam.PolicyStatement({
        effect: iam.Effect.DENY,
        actions: ["dynamodb:*"],
        resources: [active.inbox.tableArn, `${active.inbox.tableArn}/*`],
      }),
      new iam.PolicyStatement({
        effect: iam.Effect.DENY,
        actions: ["lambda:InvokeFunction", "lambda:InvokeFunctionUrl"],
        resources: [broker.functionArn, `${broker.functionArn}:*`],
      }),
    ],
  };
}
