BEGIN READ ONLY;
SET LOCAL statement_timeout = '120s';
SET LOCAL TIME ZONE 'Europe/Kyiv';
COPY (
    SELECT mobile_id, time, latitude, longitude, speed, distance
    FROM public.position
    WHERE time >= :'day'::date - interval '3 hours'
      AND time < :'day'::date + interval '1 day'
    ORDER BY mobile_id, time
) TO STDOUT WITH CSV;
ROLLBACK;
