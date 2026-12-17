import type { Definition } from './model';

type JsonObject = Record<string, unknown>;
export type BehaviorOperation = { path: string; method: string };
const object = (value: unknown): JsonObject | undefined =>
  value && typeof value === 'object' && !Array.isArray(value) ? value as JsonObject : undefined;
const objects = (value: unknown): JsonObject[] => Array.isArray(value) ? value.map(object).filter(item => item !== undefined) : [];
const strings = (value: unknown) => Array.isArray(value) ? value.filter(item => typeof item === 'string') : [];
const methods = ['get', 'put', 'post', 'delete', 'options', 'head', 'patch', 'trace'];
const versionHeader = 'x-stateflows-behavior-version';
const isVersion = (parameter: JsonObject) => parameter.in === 'header' &&
  typeof parameter.name === 'string' && parameter.name.toLowerCase() === versionHeader;
const isInstance = (parameter: JsonObject) => parameter.in === 'path' && parameter.name === 'instance';

function operationLabel(path: string, method: string) {
  const segments = path.split('/').filter(Boolean);
  const instanceIndex = segments.indexOf('{instance}');
  const words = segments.slice(instanceIndex < 0 ? 3 : instanceIndex + 1).join(' ')
    .replace(/[{}]/g, '')
    .replace(/([A-Z])([A-Z][a-z])/g, '$1 $2')
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/[-_.]+/g, ' ')
    .trim();
  if (words) return words.replace(/\b[a-z]/g, letter => letter.toUpperCase());
  if (method === 'delete') return 'Reset';
  return method === 'get' ? 'List Instances' : method.toUpperCase();
}

export function behaviorOpenApi(source: unknown, definition: Pick<Definition, 'type' | 'name' | 'version'>, instance: string, origin: string) {
  const document = object(source);
  const paths = object(document?.paths);
  if (!document || !paths || typeof document.openapi !== 'string')
    throw new Error('The host did not return an OpenAPI document.');

  const { type, name, version } = definition;
  const tag = `${type} ${name}`;
  const selected: JsonObject = {};
  const endpoints: BehaviorOperation[] = [];
  let ambiguous = 0;
  for (const [path, value] of Object.entries(paths)) {
    const item = object(value);
    if (!item || !path.startsWith('/') || path.startsWith('//') || path.includes('\\') ||
      path.includes('{instance}') !== (instance !== '')) continue;
    const operations: JsonObject = {};
    for (const method of methods) {
      const aggregate = object(item[method]);
      if (!aggregate) continue;
      const variants = objects(aggregate['x-stateflows-version-operations']);
      const matches = variants.length
        ? variants.filter(branch => Array.isArray(branch.versions) && branch.versions.includes(version))
          .map(branch => object(branch.operation)).filter(branch => branch !== undefined)
        : [aggregate];
      const scoped = matches.filter(operation => strings(operation.tags).includes(tag));
      if (scoped.length && matches.length !== 1) { ambiguous++; continue; }
      const operation = scoped[0];
      if (!operation) continue;
      const parameters = [...new Map([...objects(item.parameters), ...objects(operation.parameters)]
        .map(parameter => [JSON.stringify([parameter.in, parameter.name]), parameter])).values()];
      const selector = parameters.find(isVersion);
      const versions = object(selector?.schema)?.enum;
      if (!selector || !(variants.length || Array.isArray(versions) && versions.includes(version))) continue;
      const { servers: _servers, callbacks: _callbacks, ...details } = operation;
      const extensions = Object.fromEntries(Object.entries(details).filter(([key]) =>
        key !== 'x-stateflows-version-operations' && key !== 'x-stateflows-behavior-versions'));
      operations[method] = {
        ...extensions, tags: [tag],
        summary: typeof operation.summary === 'string' && operation.summary.trim()
          ? operation.summary : operationLabel(path, method),
        parameters: parameters.map(parameter => isVersion(parameter) || isInstance(parameter) ? {
          ...parameter,
          example: isVersion(parameter) ? version : instance,
          schema: { ...object(parameter.schema), default: isVersion(parameter) ? version : instance,
            ...(isVersion(parameter) ? { enum: [version] } : {}) }
        } : parameter)
      };
      endpoints.push({ path, method });
    }
    if (Object.keys(operations).length) selected[path] = operations;
  }
  return {
    endpoints, ambiguous,
    document: {
      openapi: document.openapi, jsonSchemaDialect: document.jsonSchemaDialect,
      info: { title: `${name} v${version}`, version: String(version) },
      paths: selected, components: document.components, security: document.security, servers: [{ url: origin }]
    }
  };
}
