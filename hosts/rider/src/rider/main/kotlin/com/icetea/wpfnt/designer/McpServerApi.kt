// The IDE's MCP server classes the bridge creates, by reflection: their constructors are not the same in every IDE
// version that has the MCP Server plugin (2025.2: McpToolDescriptor(name, description, McpToolInputSchema) and
// McpToolCallResult(content, isError); 2026.x: a descriptor with a title, a category and a McpToolSchema, and a result
// with structured content). One plugin build serves them all; an IDE whose classes fit neither form lists no designer
// tools (said in the IDE log) instead of failing. McpServerApiTest checks both forms against the real plugin jars.
package com.icetea.wpfnt.designer

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlin.coroutines.CoroutineContext

/** Creates the MCP server plugin's objects with the classes of [loader] (the one that loaded the plugin's interfaces). */
class McpServerApi(private val loader: ClassLoader, private val category: String, private val categoryName: String) {
    private fun type(name: String): Class<*> = Class.forName("com.intellij.mcpserver.$name", true, loader)
    private fun typeOrNull(name: String): Class<*>? = try { type(name) } catch (e: ClassNotFoundException) { null }

    /** The IDE's descriptor of a designer tool, from the tool's JSON schema. */
    fun descriptor(tool: BridgedTool): Any {
        val o = Json.parseToJsonElement(tool.inputSchema.toString()).jsonObject
        val properties = o["properties"]?.jsonObject ?: JsonObject(emptyMap())
        val required = o["required"]?.jsonArray?.map { it.jsonPrimitive.content }?.toSet() ?: emptySet()
        val definitionsPath = if (o.containsKey("\$defs")) "\$defs" else "definitions"
        val definitions: Map<String, JsonElement> = o[definitionsPath]?.jsonObject ?: emptyMap()
        return descriptor(tool.name, tool.title, tool.description, properties, required, definitions, definitionsPath)
    }

    /**
     * A tool's descriptor: its [name], [title], [description] and input schema (the JSON schema's properties, required
     * properties and definitions, as the designer server lists them).
     */
    fun descriptor(name: String, title: String?, description: String, properties: JsonObject, required: Set<String>, definitions: Map<String, JsonElement>, definitionsPath: String): Any {
        val descriptor = type("McpToolDescriptor")
        val schema2026 = typeOrNull("McpToolSchema")
        if (schema2026 != null) {
            val schema = schema2026.getConstructor(JsonObject::class.java, Set::class.java, Map::class.java, String::class.java)
                .newInstance(properties, required, definitions, definitionsPath)
            val categoryType = type("McpToolCategory")
            val toolCategory = categoryType.getConstructor(String::class.java, String::class.java, Boolean::class.javaPrimitiveType, Boolean::class.javaPrimitiveType, String::class.java, String::class.java)
                .newInstance(category, "com.$category", false, false, categoryName, "The $categoryName tools")
            val constructor = descriptor.constructors.single { c ->
                c.parameterCount == 9 && c.parameterTypes[4] == categoryType && c.parameterTypes[6] == schema2026
            }
            return constructor.newInstance(name, title, description, null, toolCategory, "com.$category.$name", schema, null, null)
        }
        val schema2025 = type("McpToolInputSchema")
        val schema = schema2025.getConstructor(Map::class.java, Set::class.java, Map::class.java, String::class.java)
            .newInstance(LinkedHashMap<String, JsonElement>(properties), required, definitions, definitionsPath)
        return descriptor.getConstructor(String::class.java, String::class.java, schema2025).newInstance(name, description, schema)
    }

    /** A call's result: [texts], each a text content, and whether the call failed. */
    fun result(texts: List<String>, isError: Boolean): Any {
        val contentType = type("McpToolCallResultContent")
        val textType = type("McpToolCallResultContent\$Text")
        val text = textType.getConstructor(String::class.java)
        val content = java.lang.reflect.Array.newInstance(contentType, texts.size)
        texts.forEachIndexed { i, t -> java.lang.reflect.Array.set(content, i, text.newInstance(t)) }
        val result = type("McpToolCallResult")
        val arrayType = content.javaClass
        result.constructors.firstOrNull { it.parameterCount == 3 && it.parameterTypes[0] == arrayType && it.parameterTypes[1] == JsonObject::class.java }
            ?.let { return it.newInstance(content, null, isError) }
        return result.getConstructor(arrayType, Boolean::class.javaPrimitiveType).newInstance(content, isError)
    }

    /** The project of the call in progress (the IDE's MCP server puts it in the call's coroutine context), if any. */
    fun project(context: CoroutineContext): com.intellij.openapi.project.Project? {
        for (holder in listOf("McpCallInfoKt", "ProjectContextElementKt")) {
            val type = typeOrNull(holder) ?: continue
            val method = try { type.getMethod("getProjectOrNull", CoroutineContext::class.java) } catch (e: NoSuchMethodException) { continue }
            return method.invoke(null, context) as com.intellij.openapi.project.Project?
        }
        return null
    }
}
