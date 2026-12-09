-- Trusted administrator CLI; no vehicle-control commands.
-- psql ... -v module_id=12 -v protocol=vitex-legacy -f enqueue-device-read.sql
\set ON_ERROR_STOP on
\if :{?module_id}
\else
  \echo 'Required: -v module_id=<module.id>'
  \quit 1
\endif
\if :{?protocol}
\else
  \echo 'Required: -v protocol=vitex-legacy or vitex-proto2'
  \quit 1
\endif
BEGIN;
CREATE TEMP TABLE command_target(module_id integer, protocol text CHECK(protocol IN ('vitex-legacy','vitex-proto2'))) ON COMMIT DROP;
INSERT INTO command_target VALUES(:'module_id'::integer, :'protocol');
DO $$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM public.module m JOIN command_target t ON t.module_id=m.id WHERE m.accept_data) THEN
        RAISE EXCEPTION 'Module does not exist or receiving is disabled';
    END IF;
END $$;
WITH request AS (
    SELECT gen_random_uuid() AS packet_id, gen_random_uuid() AS command_id,
        protocol || '/module/' || module_id::text AS device_id,
        CASE protocol WHEN 'vitex-legacy' THEN 'configuration.read' ELSE 'time.read' END AS code
    FROM command_target
)
INSERT INTO public.tracknet_device_outbox(id,device_id,payload,state,expires_at)
SELECT command_id,device_id,jsonb_build_object(
    'id',packet_id,'deviceId',device_id,'parentDeviceId',NULL,'time',NULL,'receivedTime',NULL,'details',NULL,
    'messages',jsonb_build_array(jsonb_build_object('type','command','id',command_id,'code',code,'arguments','{}'::jsonb))
), 'Queued',clock_timestamp()+interval '10 minutes'
FROM request
RETURNING id AS command_id,device_id,state,expires_at;
COMMIT;
