# TaskRite RabbitMQ Migration

1. Deploy the current API with `Messaging__Provider=Direct`.
2. Run the database migrator, which creates `Messaging.ProcessedMessages`.
3. Create customer-specific secrets: RabbitMQ user, password, virtual host, and Erlang cookie.
4. Start RabbitMQ:

```bash
docker compose -f docker-compose.rabbitmq.yml --profile rabbitmq up -d
```

5. Change provider to RabbitMQ:

```text
Messaging__Provider=RabbitMQ
```

6. Restart the API so hosted email and notification consumers start.
7. Check readiness:

```bash
curl http://localhost:<api-port>/health/ready
```

8. Inspect queues and DLQs in the management UI or with `rabbitmqctl list_queues` inside the container.

## Cloud Customer Example

```bash
docker compose --project-name taskrite-customer-a --env-file .env.customer-a -f docker-compose.rabbitmq.yml --profile rabbitmq up -d
```

Use a different project name and env file per customer. Avoid fixed `container_name` values so Compose project isolation keeps volumes and containers separate.

## On-Premise Direct

```text
Messaging__Provider=Direct
```

Do not start RabbitMQ. API keeps sending mail and notifications through existing services.

## Rollback

1. Set `Messaging__Provider=Direct`.
2. Restart the API.
3. Leave RabbitMQ stopped or running privately while queues are inspected.
4. Do not drop `Messaging.ProcessedMessages` until duplicate protection is no longer needed.

## Notes

By default a message is published right after the database change it belongs to was saved, so it can be lost when the process stops between the two. The notification outbox closes that gap for notifications: it saves both together. It is off by default and needs revision checks on every task change, so stop the API and switch those on in the database first:

```sql
UPDATE dbo.TaskConcurrencyPolicyV1 SET Enforced = 1 WHERE Id = 1;
```

Then start the API with all four settings:

```text
Notifications__TransactionalOutbox__Enabled=true
Notifications__OutboxDispatcher__Enabled=true
Tasks__GlobalConcurrency__Enabled=true
Chat__DurableMessages__Enabled=true
```

With the outbox on, `DeliveryControl__FollowUps__Enabled=true` lets members ask each other for an update on a task or ticket.

To go back, stop the API, remove the settings and set `Enforced` to 0 again. With `Enforced = 1` and the settings missing, the database refuses task changes.
