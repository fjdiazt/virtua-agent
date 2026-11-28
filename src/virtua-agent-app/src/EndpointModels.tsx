import { useEffect, useEffectEvent, useRef, useState } from 'react';
import { Badge, Button, Group, Stack, Text } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { listEndpointModels } from './api';

export function EndpointModels({ endpointId, disabled, onError }: { endpointId?: string; disabled?: boolean; onError?: () => void }) {
  const [models, setModels] = useState<string[] | null>(null);
  const [loading, setLoading] = useState(false);
  const request = useRef<AbortController | null>(null);

  const loadModels = useEffectEvent(() => {
    if (!request.current) void refresh(false);
  });

  useEffect(() => {
    if (!endpointId) return;
    // Let Strict Mode cancel its probe before discovery starts.
    const timer = window.setTimeout(() => loadModels(), 0);
    return () => {
      window.clearTimeout(timer);
      request.current?.abort();
      request.current = null;
    };
  }, [endpointId]);

  async function refresh(notifyAccountOnError: boolean): Promise<void> {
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
      if (notifyAccountOnError) onError?.();
    } finally {
      if (!controller.signal.aborted) setLoading(false);
    }
  }

  return (
    <Stack gap="xs">
      <Group justify="space-between">
        <Text fw={600}>Models</Text>
        <Button variant="light" loading={loading} disabled={!endpointId || disabled} onClick={() => void refresh(true)}>Refresh models</Button>
      </Group>
      {models && models.length > 0 && (
        <Group gap={6}>{models.map((model) => <Badge key={model} variant="light">{model}</Badge>)}</Group>
      )}
      {endpointId && !loading && models?.length === 0 && <Text c="dimmed">No models loaded.</Text>}
    </Stack>
  );
}
