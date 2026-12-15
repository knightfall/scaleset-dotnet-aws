// API Gateway supplies identity and time. Only the opaque body comes from the runner.
// Even the original timestamp and expiry stay unchanged on a replay. A no-op UpdateItem
// creates no stream record, so the runner cannot amplify a registration into broker work.
export function admissionRequest(tableName: string) {
  return `#set($body = $util.base64Encode($input.body))
#if($body.length() > 1368 || !$context.identity.caller || !$context.identity.userArn || !$context.identity.accountId)
{}
#else
#set($created = $context.requestTimeEpoch / 1000)
#set($ttl = $created + 172800)
${JSON.stringify({
  TableName: tableName,
  Key: { principal: { S: "$context.identity.caller" } },
  ConditionExpression:
    "attribute_not_exists(#id) OR (#body = :body AND #arn = :arn AND #account = :account)",
  UpdateExpression:
    "SET #body = if_not_exists(#body, :body), #arn = if_not_exists(#arn, :arn), " +
    "#account = if_not_exists(#account, :account), #created = if_not_exists(#created, :created), " +
    "#ttl = if_not_exists(#ttl, :ttl), #state = if_not_exists(#state, :pending)",
  ExpressionAttributeNames: {
    "#id": "principal",
    "#body": "body",
    "#arn": "userArn",
    "#account": "accountId",
    "#created": "receivedAt",
    "#ttl": "expiresAt",
    "#state": "state",
  },
  ExpressionAttributeValues: {
    ":body": { S: "$body" },
    ":arn": { S: "$context.identity.userArn" },
    ":account": { S: "$context.identity.accountId" },
    ":created": { N: "$context.requestTimeEpoch" },
    ":ttl": { N: "$ttl" },
    ":pending": { S: "pending" },
  },
  ReturnValues: "ALL_NEW",
})}
#end`;
}

export const admissionResponse = `#set($errorType = $input.path('$.__type'))
#set($item = $input.path('$.Attributes'))
#set($status = 503)
#if($errorType && $errorType.endsWith("ConditionalCheckFailedException"))
#set($status = 409)
#elseif($item.state.S == "pending")
#set($status = 202)
#elseif($item.state.S == "rejected")
#set($status = 409)
#elseif($item.state.S == "accepted" && $item.validUntil.N)
#set($until = $util.parseJson($item.validUntil.N))
#if($until > $context.requestTimeEpoch)
#set($status = 204)
#else
#set($status = 409)
#end
#end
#set($context.responseOverride.status = $status)`;
