/*
 * Copyright 2026 H2Sharp contributors.
 * Licensed under the MPL 2.0 or the EPL 1.0 (see LICENSE-H2.txt).
 *
 * A parameterized LIMIT in a derived table must not change the join result.
 */
using System;
using System.Collections.Generic;
using System.Data.Common;
using H2Sharp.Data;
using Xunit;

namespace H2Sharp.Data.Tests;

public sealed class ParameterizedLimitDerivedJoinTests
{
    [Fact]
    public void ParameterizedLimitKeepsTheJoinedLevel3Names()
    {
        using H2Connection connection = NewConnection();
        connection.Open();
        Execute(connection, """
            CREATE TABLE "Level1"(
                "Id" INT,
                "OneToOne_Required_PK_Date" DATE,
                "Level1_Optional_Id" INT,
                "Level1_Required_Id" INT,
                "OneToMany_Required_Inverse2Id" INT,
                "Level2_Optional_Id" INT,
                "Level3_Name" VARCHAR,
                "Level2_Required_Id" INT,
                "OneToMany_Required_Inverse3Id" INT)
            """);
        for (int i = 1; i <= 10; i++)
        {
            int? optional = i % 2 == 1 ? 11 - i : null;
            int? level3Optional = i % 2 == 1 ? (i == 5 ? 5 : i == 9 ? 2 : 12 - i) : null;
            Execute(connection,
                $"INSERT INTO \"Level1\" VALUES ({i}, DATE '2020-01-01', {optional?.ToString() ?? "NULL"}, 1, 1, "
                + $"{level3Optional?.ToString() ?? "NULL"}, 'L3 {i:00}', 1, 1)");
        }

        using DbCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT "l3"."Level3_Name"
            FROM (
                SELECT "l1"."Id" AS "Id0", "l1"."OneToOne_Required_PK_Date", "l1"."Level1_Required_Id", "l1"."OneToMany_Required_Inverse2Id", CASE
                    WHEN "l1"."OneToOne_Required_PK_Date" IS NOT NULL AND "l1"."Level1_Required_Id" IS NOT NULL AND "l1"."OneToMany_Required_Inverse2Id" IS NOT NULL THEN "l1"."Id"
                END AS "c"
                FROM "Level1" "l"
                LEFT JOIN (
                    SELECT "l0"."Id", "l0"."OneToOne_Required_PK_Date", "l0"."Level1_Optional_Id", "l0"."Level1_Required_Id", "l0"."OneToMany_Required_Inverse2Id"
                    FROM "Level1" "l0"
                    WHERE "l0"."OneToOne_Required_PK_Date" IS NOT NULL AND "l0"."Level1_Required_Id" IS NOT NULL AND "l0"."OneToMany_Required_Inverse2Id" IS NOT NULL
                ) AS "l1" ON "l"."Id" = "l1"."Level1_Optional_Id"
                ORDER BY CASE
                    WHEN "l1"."OneToOne_Required_PK_Date" IS NOT NULL AND "l1"."Level1_Required_Id" IS NOT NULL AND "l1"."OneToMany_Required_Inverse2Id" IS NOT NULL THEN "l1"."Id"
                END NULLS FIRST
                LIMIT $__p_0
            ) AS "s"
            LEFT JOIN (
                SELECT "l2"."Level2_Optional_Id", "l2"."Level3_Name"
                FROM "Level1" "l2"
                WHERE "l2"."Level2_Required_Id" IS NOT NULL AND "l2"."OneToMany_Required_Inverse3Id" IS NOT NULL
            ) AS "l3" ON CASE
                WHEN "s"."OneToOne_Required_PK_Date" IS NOT NULL AND "s"."Level1_Required_Id" IS NOT NULL AND "s"."OneToMany_Required_Inverse2Id" IS NOT NULL THEN "s"."Id0"
            END = "l3"."Level2_Optional_Id"
            ORDER BY "s"."c" NULLS FIRST
            """;
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = "$__p_0";
        parameter.Value = 10;
        command.Parameters.Add(parameter);

        List<string> names = [];
        using DbDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.IsDBNull(0) ? "<null>" : reader.GetString(0));
        }

        Assert.Contains("L3 05", names);
    }

    private static H2Connection NewConnection()
        => new($"Data Source=parameterized_limit_derived_{Guid.NewGuid():N};Storage=Memory");

    private static void Execute(H2Connection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        _ = command.ExecuteNonQuery();
    }
}
