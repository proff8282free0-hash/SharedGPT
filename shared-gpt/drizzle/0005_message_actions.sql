ALTER TABLE `messages` ADD `revision` integer DEFAULT 0 NOT NULL;--> statement-breakpoint
ALTER TABLE `messages` ADD `edited_at` integer;--> statement-breakpoint
ALTER TABLE `messages` ADD `deleted_at` integer;--> statement-breakpoint
CREATE INDEX `message_changes` ON `messages` (`room_id`,`recipient_id`,`sender_id`,`revision`) WHERE "messages"."revision" > 0;