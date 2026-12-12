-- Brings an existing OpenDKP database (created from the 2019 latin1 dump) in line with opendkp-db-structure.sql.
-- Run it AFTER the server is on MySQL 8.0 or 8.4, against the opendkp database, and take a snapshot first:
--   mysql -h <host> -u <user> -p opendkp < upgrade-to-mysql84.sql
-- Safe to re-run: each structural change checks whether it has already been applied.
--
-- What it does:
--   1. converts every table from latin1 to utf8mb4 / utf8mb4_0900_ai_ci (ROW_FORMAT=DYNAMIC so the wider
--      utf8mb4 keys fit, which matters for tables first created on 5.6 with the COMPACT row format)
--   2. makes character names unique per guild instead of across all guilds
--   3. drops the global unique key on admin setting names (the primary key already makes them unique per guild)
--   4. adds characters.main_change if it is missing
--
-- Before running, check that the following queries return no rows. If they do, rename or merge those rows first.
--
-- (a) Names that only differ by accents become duplicates under utf8mb4_0900_ai_ci, so the new unique key would fail:
--   SELECT clientId, CONVERT(name USING utf8mb4) COLLATE utf8mb4_0900_ai_ci AS n, COUNT(*)
--     FROM characters GROUP BY clientId, n HAVING COUNT(*) > 1;
--
-- (b) utf8mb4_0900_ai_ci does not ignore trailing spaces the way latin1_swedish_ci did, so lookups for these would stop matching:
--   SELECT 'characters', id_character, name FROM characters WHERE name <> TRIM(name)
--   UNION ALL SELECT 'items', id_item, name FROM items WHERE name <> TRIM(name)
--   UNION ALL SELECT 'user_x_character', id_character, user FROM user_x_character WHERE user <> TRIM(user);

SET NAMES utf8mb4 COLLATE utf8mb4_0900_ai_ci;
SET @OLD_FOREIGN_KEY_CHECKS = @@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS = 0;

ALTER DATABASE CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;

-- 2 & 3: drop the global unique keys before converting, so the conversion cannot trip over them
SET @s = (SELECT IF(COUNT(*) > 0, 'ALTER TABLE `characters` DROP INDEX `name_UNIQUE`', 'DO 0')
            FROM information_schema.statistics
           WHERE table_schema = DATABASE() AND table_name = 'characters' AND index_name = 'name_UNIQUE');
PREPARE st FROM @s; EXECUTE st; DEALLOCATE PREPARE st;

SET @s = (SELECT IF(COUNT(*) > 0, 'ALTER TABLE `admin_settings` DROP INDEX `setting_name_UNIQUE`', 'DO 0')
            FROM information_schema.statistics
           WHERE table_schema = DATABASE() AND table_name = 'admin_settings' AND index_name = 'setting_name_UNIQUE');
PREPARE st FROM @s; EXECUTE st; DEALLOCATE PREPARE st;

-- 1: character set conversion (re-running on an already converted table just rebuilds it)
ALTER TABLE `clients`            ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `admin_settings`     ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `audit`              ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `cache`              ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `characters`         ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `adjustments`        ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `items`              ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `pools`              ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `raids`              ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `items_x_characters` ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `ticks`              ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `ticks_x_characters` ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `user_requests`      ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
ALTER TABLE `user_x_character`   ROW_FORMAT=DYNAMIC, CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;

-- 4: main_change
SET @s = (SELECT IF(COUNT(*) = 0, 'ALTER TABLE `characters` ADD COLUMN `main_change` datetime DEFAULT NULL AFTER `guild`', 'DO 0')
            FROM information_schema.columns
           WHERE table_schema = DATABASE() AND table_name = 'characters' AND column_name = 'main_change');
PREPARE st FROM @s; EXECUTE st; DEALLOCATE PREPARE st;

-- 2: per-guild character name uniqueness
SET @s = (SELECT IF(COUNT(*) = 0, 'ALTER TABLE `characters` ADD UNIQUE KEY `client_name_UNIQUE` (`clientId`,`name`)', 'DO 0')
            FROM information_schema.statistics
           WHERE table_schema = DATABASE() AND table_name = 'characters' AND index_name = 'client_name_UNIQUE');
PREPARE st FROM @s; EXECUTE st; DEALLOCATE PREPARE st;

SET FOREIGN_KEY_CHECKS = @OLD_FOREIGN_KEY_CHECKS;
