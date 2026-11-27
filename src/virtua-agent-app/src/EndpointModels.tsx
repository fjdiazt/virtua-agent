import { useEffect, useRef, useState } from 'react';
import { Badge, Button, Group, Stack, Text } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { listEndpointModels } from './api';

export function EndpointModels({ endpointId, onError }: { endpointId?: string; onError?: () => void }) {
  const [models, setModels] = useState<string[]>([]);
  const [loading, setLoading] = useState(false);
  const request = useRef<AbortController | null>(null);

  useEffect(() => () => request.current?.abort(), []);

  async function refresh() {
    if (!endpointId) return;
    request.current?.abort();
    const controller = new AbortController();
    request.current = controller;
    setLoading(true);
    try {
      const result = await listEndpointModels(endpointId, controller.signal);
      if (!controller.signal.aborted) setModels(result);
    } catch (error) {
      if (controller.signal.aborted) return;
      setModels([]);
      notifications.show({ color: 'red', message: error instanceof Error ? error.message : 'Failed to load models' });
      onError?.();
    } finally {
      if (!controller.signal.aborted) setLoading(false);
    }
  }

  return (
    <Stack gap="xs">
      <Group justify="space-between">
        <Text fw={600}>Models</Text>
        <Button variant="light" loading={loading} disabled={!endpointId} onClick={() => void refresh()}>Refresh models</Button>
      </Group>
      {models.length > 0 && (
        <Group gap={6}>{models.map((model) => <Badge key={model} variant="light">{model}</Badge>)}</Group>
      )}
      {endpointId && models.length === 0 && <Text c="dimmed">No models loaded.</Text>}
    </Stack>
  );
}
