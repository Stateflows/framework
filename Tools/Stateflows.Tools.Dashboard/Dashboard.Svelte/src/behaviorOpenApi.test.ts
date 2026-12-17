import { describe, expect, it } from 'vitest';
import { behaviorOpenApi } from './behaviorOpenApi';

const scope = { type: 'StateMachine', name: 'WholesaleReview', version: 1 };
const origin = 'http://127.0.0.1:5190';
const path = '/apis/wholesale/{instance}/approve';
const selector = { in: 'header', name: 'x-stateflows-behavior-version', schema: { type: 'integer', enum: [1, 2] } };
const instanceParameter = { in: 'path', name: 'instance', required: true, schema: { type: 'string' } };
const operation = {
  tags: ['StateMachine WholesaleReview'],
  parameters: [selector, instanceParameter],
  servers: [{ url: 'https://other.invalid' }]
};

describe('instance OpenAPI scoping', () => {
  it('uses the exact version branch and preserves its schema and security references', () => {
    const components = { schemas: { Legacy: { type: 'object' } }, securitySchemes: { Token: { type: 'http', scheme: 'bearer' } } };
    const requestBody = { content: { 'application/json': { schema: { $ref: '#/components/schemas/Legacy' } } } };
    const result = behaviorOpenApi({
      openapi: '3.1.0', components, security: [{ Token: [] }],
      paths: {
        [path]: { post: { ...operation, 'x-stateflows-version-operations': [
          { versions: [1], operation: { ...operation, requestBody } },
          { versions: [2], operation: { ...operation, summary: 'Version two only' } }
        ] } },
        '/apis/wholesale/{instance}/v2-only': { get: { ...operation, parameters: [{ ...selector, schema: { enum: [2] } }] } },
        '/apis/retail/{instance}': { get: { ...operation, tags: ['StateMachine RetailReview'] } },
        '/apis/wholesale/approve': { post: operation }
      }
    }, scope, 'order-17', origin);
    const document = result.document;
    expect(result.endpoints).toEqual([{ method: 'post', path }]);
    expect(Object.keys(document.paths)).toEqual([path]);
    expect(document.paths[path]).toEqual({ post: { tags: operation.tags, summary: 'Approve', requestBody, parameters: [
      { ...selector, example: 1, schema: { type: 'integer', enum: [1], default: 1 } },
      { ...instanceParameter, example: 'order-17', schema: { type: 'string', default: 'order-17' } }
    ] } });
    expect(document.components).toEqual(components);
    expect(document.security).toEqual([{ Token: [] }]);
    expect(document.servers).toEqual([{ url: origin }]);
  });

  it('labels default-instance subroutes and keeps authored summaries', () => {
    const root = '/stateflows-dashboard/stateMachines/WholesaleReview';
    const result = behaviorOpenApi({ openapi: '3.1.0', paths: {
      [`${root}/startChecks`]: { post: operation },
      [`${root}/input/int32`]: { post: operation },
      [`${root}/finalize`]: { post: { ...operation, summary: 'Finish review' } },
      [root]: { get: operation, delete: operation }
    } }, scope, '', origin);
    expect(Object.values(result.document.paths)).toEqual([
      { post: expect.objectContaining({ summary: 'Start Checks' }) },
      { post: expect.objectContaining({ summary: 'Input Int32' }) },
      { post: expect.objectContaining({ summary: 'Finish review' }) },
      { get: expect.objectContaining({ summary: 'List Instances' }), delete: expect.objectContaining({ summary: 'Reset' }) }
    ]);
  });

  it('does not advertise a shared operation with unresolved dispatch scope', () => {
    const result = behaviorOpenApi({ openapi: '3.1.0', paths: { [path]: { post: {
      ...operation, 'x-stateflows-version-operations': [
        { versions: [1], operation }, { versions: [1], operation }
      ]
    } } } }, scope, 'order-17', origin);
    expect(result.endpoints).toEqual([]);
    expect(result.ambiguous).toBe(1);
  });
});
